# SPDX-License-Identifier: 0BSD
"""Editable inspection graph for the four-layer Wii GX additive material."""

import bpy


def _bind_elapsed_seconds(socket):
    driver = socket.driver_add("default_value").driver
    driver.type = "SCRIPTED"
    driver.expression = "max(0, (frame - start_frame) * fps_base / fps)"
    for name, path in (("start_frame", "frame_start"), ("fps_base", "render.fps_base"), ("fps", "render.fps")):
        variable = driver.variables.new()
        variable.name = name
        variable.type = "SINGLE_PROP"
        variable.targets[0].id_type = "SCENE"
        variable.targets[0].id = bpy.context.scene
        variable.targets[0].data_path = path


def apply(material, textures, samplers, u_velocity, color_layer, configure_unlit):
    tree = material.node_tree
    tree.nodes.clear()

    def node(kind, label, x, y, parent=None):
        result = tree.nodes.new(kind)
        result.name = result.label = label
        result.parent = parent
        result.location = (x, y)
        return result

    def wire(value, socket):
        if isinstance(value, (float, int, tuple)):
            socket.default_value = value
        else:
            tree.links.new(value, socket)

    def scalar(operation, label, parent, x, y, *inputs):
        result = node("ShaderNodeMath", label, x, y, parent)
        result.operation = operation
        for index, value in enumerate(inputs):
            wire(value, result.inputs[index])
        return result.outputs["Value"]

    def vector(operation, label, parent, x, y, first, second=None):
        result = node("ShaderNodeVectorMath", label, x, y, parent)
        result.operation = operation
        wire(first, result.inputs[0])
        if second is not None:
            wire(second, result.inputs["Scale"] if operation == "SCALE" else result.inputs[1])
        return result.outputs["Vector"]

    def round_rgb(value, label, parent, x, y, cap=False):
        rounded = vector("ADD", label + " round offset", parent, x, y, value, (0.5, 0.5, 0.5))
        rounded = vector("FLOOR", label, parent, x + 180, y, rounded)
        return (vector("MINIMUM", label + " saturate", parent, x + 360, y, rounded, (255.0, 255.0, 255.0))
                if cap else rounded)

    def strength(value, label, parent, x, y):
        # GX expands a byte coefficient to 0..256 by adding its high bit.
        halves = scalar("MULTIPLY", label + " high bit source", parent, x, y, value, 1 / 128)
        high_bit = scalar("FLOOR", label + " high bit", parent, x + 175, y, halves)
        expanded = scalar("ADD", label + " coefficient byte", parent, x + 350, y, value, high_bit)
        return scalar("MULTIPLY", label + " fraction", parent, x + 525, y, expanded, 1 / 256)

    vertex = node("ShaderNodeVertexColor", "Original vertex RGBA", -1080, 250)
    vertex.layer_name = color_layer
    # Model RGB is byte / 128 and alpha is byte / 255.
    vertex_scaled = vector("SCALE", "Vertex RGB codes", None, -860, 250, vertex.outputs["Color"], 128.0)
    vertex_rgb = round_rgb(vertex_scaled, "Vertex RGB bytes", None, -660, 250)
    raster_a = scalar("MULTIPLY_ADD", "Vertex alpha scale", None, -860, -40, vertex.outputs["Alpha"], 255.0, 0.5)
    raster_a = scalar("FLOOR", "Vertex alpha byte", None, -660, -40, raster_a)
    raster_weight = strength(raster_a, "Vertex alpha", None, -460, -40)

    motion = node("NodeFrame", "UV1 scroll · authored U per second", -1080, -450)
    seconds = node("ShaderNodeValue", "Elapsed seconds", 0, 0, motion).outputs["Value"]
    _bind_elapsed_seconds(seconds)
    milliseconds = scalar("MULTIPLY", "Elapsed milliseconds", motion, 180, 0, seconds, 1000.0)
    milliseconds = scalar("FLOOR", "Whole milliseconds", motion, 360, 0, milliseconds)
    time = scalar("MULTIPLY", "GX clock seconds", motion, 540, 0, milliseconds, 0.001)
    phase = scalar("MULTIPLY", "Authored U scroll", motion, 720, 0, time, u_velocity)
    shifted = scalar("ADD", "Shifted U translation", motion, 900, 0, phase, 8.0)
    integer = scalar("TRUNC", "Truncated shifted U", motion, 1080, -180, shifted)
    groups = scalar("MULTIPLY", "Sixteen-unit groups", motion, 1260, -180, integer, 1.0 / 16.0)
    block = scalar("FLOOR", "Masked integer groups", motion, 1440, -180, groups)
    block = scalar("MULTIPLY", "Masked U translation", motion, 1620, -180, block, 16.0)
    remainder = scalar("SUBTRACT", "Signed partial period", motion, 1800, 0, shifted, block)
    negative = scalar("LESS_THAN", "Negative partial period", motion, 1980, -180, remainder, 0.0)
    correction = scalar("MULTIPLY_ADD", "Signed center correction", motion, 2160, -180, negative, 16.0, -8.0)
    offset = scalar("ADD", "Wrapped U translation", motion, 2340, 0, remainder, correction)
    delta = node("ShaderNodeCombineXYZ", "UV1 offset", 2520, 0, motion)
    tree.links.new(offset, delta.inputs["X"])

    combined = None
    base_alpha = None
    uv_names = ("UVMap", "UVMap.001", "UVMap.002", "UVMap.003")
    for index, (image, sampler, uv_name) in enumerate(zip(textures, samplers, uv_names)):
        frame = node("NodeFrame", f"Layer {index} · {uv_name}", 1150, 350 - 820 * index)
        uv = node("ShaderNodeUVMap", "Authored UV coordinates", 0, 0, frame)
        uv.uv_map = uv_name
        coordinates = uv.outputs["UV"]
        if index == 1:
            coordinates = vector("ADD", "Scroll UV1", frame, 180, 0, coordinates, delta.outputs["Vector"])
        tex = node("ShaderNodeTexImage", f"Layer {index} color and coverage", 390, 0, frame)
        tex.image = image
        tex.extension = "EXTEND" if sampler["clamp"] else "REPEAT"
        tex.interpolation = "Linear"
        tex["Wii GX LOD bias"] = sampler["lodBias"]
        tex["Wii GX maximum mip"] = sampler["maxMip"]
        tree.links.new(coordinates, tex.inputs["Vector"])

        konst = (66, 193, 204) if index == 0 else (255, 255, 255)
        tint = tuple((code + (code >> 7)) / 128 for code in konst)
        lit = vector("MULTIPLY", "Vertex × konst, scale two", frame, 730, -400, vertex_rgb, tint)
        lit = round_rgb(lit, "Vertex shade bytes", frame, 920, -400, cap=True)
        halves = vector("SCALE", "Shade high bit source", frame, 1470, -400, lit, 1 / 128)
        high_bit = vector("FLOOR", "Shade high bit", frame, 1650, -400, halves)
        expanded = vector("ADD", "Expanded vertex shade", frame, 1830, -400, lit, high_bit)
        modulator = vector("SCALE", "Diffuse scale two", frame, 2010, -400, expanded, 1 / 128)
        color = vector("SCALE", "Texture RGB codes", frame, 730, 0, tex.outputs["Color"], 255.0)
        color = round_rgb(color, "Texture RGB bytes", frame, 920, 0)
        color = vector("MULTIPLY", "Texture × vertex shade", frame, 2210, 0, color, modulator)
        color = round_rgb(color, "Shaded texture bytes", frame, 2400, 0, cap=True)

        alpha = scalar("MULTIPLY_ADD", "Texture alpha codes", frame, 730, -200, tex.outputs["Alpha"], 255.0, 0.5)
        alpha = scalar("FLOOR", "Texture alpha byte", frame, 920, -200, alpha)
        alpha = scalar("MULTIPLY_ADD", "Texture × vertex alpha", frame, 1110, -200, alpha, raster_weight, 0.5)
        alpha = scalar("FLOOR", "Layer coverage byte", frame, 1300, -200, alpha)
        if index == 0:
            combined = color
            base_alpha = scalar("MULTIPLY", "Framebuffer alpha", frame, 1490, -200, alpha, 1 / 255)
            continue

        factor = strength(alpha, "Layer coverage", frame, 1490, -200)
        mix = node("ShaderNodeMixRGB", "Composite with previous layers", 2950, 0, frame)
        tree.links.new(factor, mix.inputs["Fac"])
        tree.links.new(combined, mix.inputs["Color1"])
        tree.links.new(color, mix.inputs["Color2"])
        combined = round_rgb(mix.outputs["Color"], "Composited RGB bytes", frame, 3140, 0)

    transfer = node("NodeFrame", "Source RGB to scene-linear", 5060, 350)
    encoded = node("ShaderNodeSeparateColor", "Encoded RGB", 0, 0, transfer)
    normalized = vector("SCALE", "Normalize RGB bytes", transfer, -200, 0, combined, 1 / 255)
    tree.links.new(normalized, encoded.inputs["Color"])
    linear = node("ShaderNodeCombineColor", "Scene-linear RGB", 1230, 0, transfer)
    for channel, row in zip(("Red", "Green", "Blue"), (0, -420, -840)):
        code = encoded.outputs[channel]
        low = scalar("MULTIPLY", "Linear segment", transfer, 180, row, code, 1 / 12.92)
        base = scalar("MULTIPLY_ADD", "sRGB curve base", transfer, 180, row - 200, code, 1 / 1.055, 0.055 / 1.055)
        high = scalar("POWER", "Power curve segment", transfer, 390, row - 200, base, 2.4)
        above = scalar("GREATER_THAN", "Above sRGB breakpoint", transfer, 390, row, code, 0.04045)
        delta = scalar("SUBTRACT", "Curve minus linear", transfer, 600, row - 200, high, low)
        result = scalar("MULTIPLY_ADD", "Select sRGB segment", transfer, 820, row, delta, above, low)
        tree.links.new(result, linear.inputs[channel])

    surface = node("ShaderNodeBsdfPrincipled", "Source-alpha-over viewport approximation", 6630, 350)
    configure_unlit(surface, (1.0, 1.0, 1.0, 1.0))
    emission = surface.inputs.get("Emission Color") or surface.inputs["Emission"]
    tree.links.new(linear.outputs["Color"], emission)
    geometry = node("ShaderNodeNewGeometry", "GX front-face culling", 6230, -140)
    visible = scalar("MULTIPLY", "Cull front faces", None, 6430, -140, base_alpha, geometry.outputs["Backfacing"])
    tree.links.new(visible, surface.inputs["Alpha"])
    output = node("ShaderNodeOutputMaterial", "Surface", 6900, 350)
    tree.links.new(surface.outputs["BSDF"], output.inputs["Surface"])
    material.use_backface_culling = False
