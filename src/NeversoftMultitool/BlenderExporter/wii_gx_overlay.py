# SPDX-License-Identifier: 0BSD
"""Editable material for the qualified Wii GX diffuse overlay program."""


def apply(material, base_image, overlay_image, color_layer, configure_unlit):
    tree = material.node_tree
    tree.nodes.clear()

    def node(kind, label, x, y, parent=None):
        result = tree.nodes.new(kind)
        result.name = result.label = label
        result.parent = parent
        result.location = (x, y)
        return result

    def sample(image, label, uv_name, row):
        uv = node("ShaderNodeUVMap", uv_name, -820, row)
        uv.uv_map = uv_name
        sampler = node("ShaderNodeTexImage", label, -620, row)
        sampler.image = image
        sampler.extension = "REPEAT"
        sampler.interpolation = "Linear"
        tree.links.new(uv.outputs["UV"], sampler.inputs["Vector"])
        return sampler

    def scale(socket, factor, label, x, y):
        result = node("ShaderNodeVectorMath", label, x, y)
        result.operation = "SCALE"
        result.inputs["Scale"].default_value = factor
        tree.links.new(socket, result.inputs[0])
        return result.outputs["Vector"]

    def saturate(socket, label, x, y):
        # Authored color bytes are nonnegative, so the upper bound is the only
        # saturation limit that can change the source values.
        result = node("ShaderNodeVectorMath", label, x, y)
        result.operation = "MINIMUM"
        result.inputs[1].default_value = (1.0, 1.0, 1.0)
        tree.links.new(socket, result.inputs[0])
        return result.outputs["Vector"]

    base = sample(base_image, "Base diffuse", "UVMap", 420)
    overlay = sample(overlay_image, "Overlay diffuse and coverage", "UVMap.001", -110)
    vertex = node("ShaderNodeVertexColor", "Authored vertex RGBA", -820, -640)
    vertex.layer_name = color_layer
    # The model stores vertex RGB as byte / 128 and alpha as byte / 255.
    doubled_rgb = scale(vertex.outputs["Color"], 256 / 255, "Twice normalized vertex RGB", -620, -640)
    shade = saturate(doubled_rgb, "Clamp vertex RGB", -420, -640)
    modulator = scale(shade, 2.0, "Diffuse scale", -220, -640)

    def tinted(sampler, label, row):
        product = node("ShaderNodeVectorMath", label + " × shade", -220, row)
        product.operation = "MULTIPLY"
        tree.links.new(sampler.outputs["Color"], product.inputs[0])
        tree.links.new(modulator, product.inputs[1])
        return saturate(product.outputs["Vector"], "Clamp " + label, 0, row)

    base_rgb = tinted(base, "Base diffuse", 420)
    overlay_rgb = tinted(overlay, "Overlay diffuse", -110)
    coverage = node("ShaderNodeMath", "Overlay coverage × vertex alpha", 0, -420)
    coverage.operation = "MULTIPLY"
    coverage.use_clamp = True
    tree.links.new(overlay.outputs["Alpha"], coverage.inputs[0])
    tree.links.new(vertex.outputs["Alpha"], coverage.inputs[1])

    mix = node("ShaderNodeMixRGB", "Mix diffuse layers", 230, 290)
    tree.links.new(coverage.outputs["Value"], mix.inputs["Fac"])
    tree.links.new(base_rgb, mix.inputs["Color1"])
    tree.links.new(overlay_rgb, mix.inputs["Color2"])
    # Both images deliver encoded RGB bytes. Decode the composited result once
    # so Blender can apply its view transform to scene-linear emission.
    transfer = node("NodeFrame", "Source RGB to scene-linear", 470, 290)

    def transfer_math(operation, label, x, y, *values):
        result = node("ShaderNodeMath", label, x, y, transfer)
        result.operation = operation
        for index, value in enumerate(values):
            if isinstance(value, float):
                result.inputs[index].default_value = value
            else:
                tree.links.new(value, result.inputs[index])
        return result.outputs["Value"]

    encoded = node("ShaderNodeSeparateColor", "Encoded RGB", 0, 0, transfer)
    linear = node("ShaderNodeCombineColor", "Scene-linear RGB", 1060, 0, transfer)
    tree.links.new(mix.outputs["Color"], encoded.inputs["Color"])
    for channel, row in zip(("Red", "Green", "Blue"), (0, -580, -1160)):
        value = encoded.outputs[channel]
        low = transfer_math("MULTIPLY", "Linear sRGB segment", 180, row, value, 1 / 12.92)
        base = transfer_math("MULTIPLY_ADD", "sRGB curve base", 180, row - 190,
                             value, 1 / 1.055, 0.055 / 1.055)
        high = transfer_math("POWER", "Power curve sRGB segment", 390, row - 190, base, 2.4)
        above = transfer_math("GREATER_THAN", "Above sRGB breakpoint", 390, row - 380, value, 0.04045)
        delta = transfer_math("SUBTRACT", "Curve minus linear", 600, row - 190, high, low)
        decoded = transfer_math("MULTIPLY_ADD", "Select sRGB segment", 820, row, delta, above, low)
        tree.links.new(decoded, linear.inputs[channel])

    surface = node("ShaderNodeBsdfPrincipled", "Wii GX opaque surface", 1810, 290)
    configure_unlit(surface, (1.0, 1.0, 1.0, 1.0))
    emission_input = surface.inputs.get("Emission Color") or surface.inputs["Emission"]
    tree.links.new(linear.outputs["Color"], emission_input)
    output = node("ShaderNodeOutputMaterial", "Surface", 2100, 290)
    tree.links.new(surface.outputs["BSDF"], output.inputs["Surface"])

    # Blender's material cull option removes back faces. The GX program
    # removes front faces, so only geometrically back-facing rays are visible.
    geometry = node("ShaderNodeNewGeometry", "GX front-face culling", 230, -50)
    tree.links.new(geometry.outputs["Backfacing"], surface.inputs["Alpha"])
    material.use_backface_culling = False
