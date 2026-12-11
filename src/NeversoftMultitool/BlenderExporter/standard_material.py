# SPDX-License-Identifier: 0BSD
"""Portable Blender material graphs and texture samplers for Neversoft model exports."""

import bpy


def set_if_present(target, name, value):
    if hasattr(target, name):
        try:
            setattr(target, name, value)
            return True
        except Exception:
            return False
    return False


def clear_default_nodes(material):
    nt = material.node_tree
    for node in list(nt.nodes):
        nt.nodes.remove(node)
    return nt


def _new_standard_image_node(node_tree, image, wrap_u, wrap_v, nearest, lighting):
    """Portable sampling with independent axes; mixed linear uses base-level taps.

    Folding UVs before a single linear lookup loses repeat seam taps. Address
    each integer texel instead, then interpolate the decoded RGB and alpha.
    Native LOD, quantized filtering and authored mip selection are separate.
    """
    modes = {"Repeat": "REPEAT", "ClampToEdge": "EXTEND", "MirroredRepeat": "MIRROR"}
    wrap_u = "MirroredRepeat" if wrap_u == "MirrorRepeat" else wrap_u
    wrap_v = "MirroredRepeat" if wrap_v == "MirrorRepeat" else wrap_v
    if wrap_u not in modes or wrap_v not in modes:
        raise ValueError("Unsupported standard texture wrap mode")
    if wrap_u == wrap_v:
        texture = node_tree.nodes.new("ShaderNodeTexImage")
        texture.image = image
        texture.name = texture.label = f"STANDARD_{lighting.upper()}_TEXTURE"
        texture.extension = modes[wrap_u]
        texture.interpolation = "Closest" if nearest else "Linear"
        return texture

    width, height = image.size
    if width < 1 or height < 1:
        raise ValueError("Standard texture has no pixels to sample")
    group = bpy.data.node_groups.new(f"Standard {lighting} sampler " + image.name, "ShaderNodeTree")
    group.interface.new_socket(name="Vector", in_out="INPUT", socket_type="NodeSocketVector")
    group.interface.new_socket(name="Color", in_out="OUTPUT", socket_type="NodeSocketColor")
    group.interface.new_socket(name="Alpha", in_out="OUTPUT", socket_type="NodeSocketFloat")

    def node(kind, name):
        result = group.nodes.new(kind)
        result.name = result.label = f"STANDARD_{lighting.upper()}_{name}"
        return result

    def math_node(operation, name, *values):
        result = node("ShaderNodeMath", name)
        result.operation = operation
        for index, value in enumerate(values):
            if isinstance(value, (int, float)):
                result.inputs[index].default_value = value
            else:
                group.links.new(value, result.inputs[index])
        return result.outputs[0]

    inputs = node("NodeGroupInput", "INPUT")
    split = node("ShaderNodeSeparateXYZ", "UV")
    group.links.new(inputs.outputs["Vector"], split.inputs["Vector"])

    def axis(component, size, wrap):
        scaled = math_node("MULTIPLY", component + "_SCALED", split.outputs[component], size)
        texel = scaled if nearest else math_node("SUBTRACT", component + "_TEXEL", scaled, 0.5)
        lower = math_node("FLOOR", component + "_LOWER", texel)
        fraction = math_node("SUBTRACT", component + "_FRACTION", texel, lower)
        taps = (lower,) if nearest else (lower, math_node("ADD", component + "_UPPER", lower, 1.0))
        centers = []
        for index, tap in enumerate(taps):
            name = component + "_" + str(index)
            if wrap == "ClampToEdge":
                positive = math_node("MAXIMUM", name + "_POSITIVE", tap, 0.0)
                addressed = math_node("MINIMUM", name + "_CLAMPED", positive, size - 1)
            else:
                period_size = size * (2 if wrap == "MirroredRepeat" else 1)
                quotient = math_node("DIVIDE", name + "_QUOTIENT", tap, period_size)
                period = math_node("FLOOR", name + "_PERIOD", quotient)
                cycles = math_node("MULTIPLY", name + "_CYCLES", period, period_size)
                addressed = math_node("SUBTRACT", name + "_WRAPPED", tap, cycles)
                if wrap == "MirroredRepeat":
                    reflected = math_node("SUBTRACT", name + "_REFLECTED", 2 * size - 1, addressed)
                    addressed = math_node("MINIMUM", name + "_MIRRORED", addressed, reflected)
            center = math_node("ADD", name + "_CENTER", addressed, 0.5)
            centers.append(math_node("DIVIDE", name + "_UV", center, size))
        return centers, fraction

    u, fu = axis("X", width, wrap_u)
    v, fv = axis("Y", height, wrap_v)
    samples = {}
    for y, v_coord in enumerate(v):
        for x, u_coord in enumerate(u):
            suffix = str(x) + str(y)
            coord = node("ShaderNodeCombineXYZ", "TAP_UV_" + suffix)
            group.links.new(u_coord, coord.inputs["X"])
            group.links.new(v_coord, coord.inputs["Y"])
            tap = node("ShaderNodeTexImage", "TEXTURE_" + suffix)
            tap.image = image
            tap.interpolation = "Closest"
            tap.extension = "EXTEND"
            group.links.new(coord.outputs["Vector"], tap.inputs["Vector"])
            samples[x, y] = (tap.outputs["Color"], tap.outputs["Alpha"])

    def mix(name, factor, low, high):
        color = node("ShaderNodeMixRGB", name + "_COLOR")
        group.links.new(factor, color.inputs["Fac"])
        group.links.new(low[0], color.inputs["Color1"])
        group.links.new(high[0], color.inputs["Color2"])
        delta = math_node("SUBTRACT", name + "_ALPHA_DELTA", high[1], low[1])
        weighted = math_node("MULTIPLY", name + "_ALPHA_WEIGHT", delta, factor)
        alpha = math_node("ADD", name + "_ALPHA", low[1], weighted)
        return color.outputs["Color"], alpha

    color, alpha = samples[0, 0] if nearest else mix(
        "BILINEAR", fv, mix("ROW_0", fu, samples[0, 0], samples[1, 0]),
        mix("ROW_1", fu, samples[0, 1], samples[1, 1]))
    output = node("NodeGroupOutput", "OUTPUT")
    group.links.new(color, output.inputs["Color"])
    group.links.new(alpha, output.inputs["Alpha"])
    texture = node_tree.nodes.new("ShaderNodeGroup")
    texture.node_tree = group
    texture.name = texture.label = f"STANDARD_{lighting.upper()}_TEXTURE"
    texture[f"neversoft_standard_{lighting}_sampler"] = "base_level_nearest" if nearest else "base_level_bilinear"
    uv = node_tree.nodes.new("ShaderNodeUVMap")
    uv.name = uv.label = f"STANDARD_{lighting.upper()}_TEXTURE_UV"
    uv.uv_map = "UVMap"
    node_tree.links.new(uv.outputs["UV"], texture.inputs["Vector"])
    return texture


def build_standard_shader(material, base_color, image, alpha_mode, alpha_cutoff, wrap_u, wrap_v, nearest, unlit,
                          color_layer, *, texture_alpha_only=False, blend_cutoff=None, strict_alpha_test=False,
                          additive=False):
    """Build the projected RGB and coverage graph from the declared material inputs."""
    nt = clear_default_nodes(material)
    lighting = "unlit" if unlit else "lit"

    def node(kind, name):
        result = nt.nodes.new(kind)
        result.name = result.label = f"STANDARD_{lighting.upper()}_{name}"
        return result

    vertex = node("ShaderNodeVertexColor", "VERTEX_COLOR")
    vertex.layer_name = color_layer
    color = node("ShaderNodeMixRGB", "BASE_COLOR")
    color.blend_type = "MULTIPLY"
    color.inputs["Fac"].default_value = 1.0
    color.inputs["Color2"].default_value = base_color
    nt.links.new(vertex.outputs["Color"], color.inputs["Color1"])
    color_value = color.outputs["Color"]
    texture = None
    if image is not None:
        texture = _new_standard_image_node(nt, image, wrap_u, wrap_v, nearest, lighting)
        modulate = node("ShaderNodeMixRGB", "MODULATE_COLOR")
        modulate.blend_type = "MULTIPLY"
        modulate.inputs["Fac"].default_value = 1.0
        nt.links.new(color_value, modulate.inputs["Color1"])
        nt.links.new(texture.outputs["Color"], modulate.inputs["Color2"])
        color_value = modulate.outputs["Color"]

    if unlit:
        shader = node("ShaderNodeEmission", "EMISSION")
        shader.inputs["Strength"].default_value = 1.0
        nt.links.new(color_value, shader.inputs["Color"])
        surface_shader = shader.outputs["Emission"]
    else:
        shader = node("ShaderNodeBsdfPrincipled", "PRINCIPLED")
        nt.links.new(color_value, shader.inputs["Base Color"])
        surface_shader = shader.outputs["BSDF"]
    output = node("ShaderNodeOutputMaterial", "OUTPUT")
    mode = alpha_mode if alpha_mode in ("mask", "blend") else "opaque"
    material[f"neversoft_standard_{lighting}_material_projection"] = f"portable_{lighting}"
    material["neversoft_viewport_blend_hint"] = mode
    set_if_present(material, "surface_render_method", "BLENDED" if mode == "blend" else "DITHERED")
    set_if_present(material, "blend_method", "BLEND" if mode == "blend" else "HASHED" if mode == "mask" else "OPAQUE")
    if mode == "opaque":
        nt.links.new(surface_shader, output.inputs["Surface"])
        return texture

    if texture_alpha_only:
        if texture is None:
            raise ValueError("A texture-alpha material requires its diffuse image")
        alpha_value = texture.outputs["Alpha"]
    else:
        alpha = node("ShaderNodeMath", "BASE_ALPHA")
        alpha.operation = "MULTIPLY"
        alpha.inputs[1].default_value = base_color[3]
        nt.links.new(vertex.outputs["Alpha"], alpha.inputs[0])
        alpha_value = alpha.outputs["Value"]
        if texture is not None:
            textured_alpha = node("ShaderNodeMath", "TEXTURE_ALPHA")
            textured_alpha.operation = "MULTIPLY"
            nt.links.new(alpha_value, textured_alpha.inputs[0])
            nt.links.new(texture.outputs["Alpha"], textured_alpha.inputs[1])
            alpha_value = textured_alpha.outputs["Value"]
    cutoff = alpha_cutoff if mode == "mask" else blend_cutoff
    if cutoff is not None:
        test = node("ShaderNodeMath", "ALPHA_TEST")
        test.operation = "GREATER_THAN" if strict_alpha_test else "LESS_THAN"
        test.inputs[1].default_value = float(cutoff)
        nt.links.new(alpha_value, test.inputs[0])
        coverage = test.outputs["Value"]
        if not strict_alpha_test:
            invert = node("ShaderNodeMath", "COVERAGE")
            invert.operation = "SUBTRACT"
            invert.inputs[0].default_value = 1.0
            nt.links.new(coverage, invert.inputs[1])
            coverage = invert.outputs["Value"]
        if mode == "blend":
            # Test the filtered sample. Surviving fragments retain its fractional alpha.
            tested = node("ShaderNodeMath", "TESTED_ALPHA")
            tested.operation = "MULTIPLY"
            nt.links.new(alpha_value, tested.inputs[0])
            nt.links.new(coverage, tested.inputs[1])
            alpha_value = tested.outputs["Value"]
        else:
            alpha_value = coverage

    transparent = node("ShaderNodeBsdfTransparent", "TRANSPARENT")
    if additive:
        if not unlit or mode != "blend":
            raise ValueError("Additive projection requires an unlit blended material")
        surface = node("ShaderNodeAddShader", "ADDITIVE_SURFACE")
        nt.links.new(alpha_value, shader.inputs["Strength"])
        nt.links.new(transparent.outputs["BSDF"], surface.inputs[0])
        nt.links.new(surface_shader, surface.inputs[1])
        nt.links.new(surface.outputs["Shader"], output.inputs["Surface"])
        material["neversoft_viewport_blend_hint"] = "additive"
        return texture

    surface = node("ShaderNodeMixShader", "SURFACE")
    nt.links.new(alpha_value, surface.inputs[0])
    nt.links.new(transparent.outputs["BSDF"], surface.inputs[1])
    nt.links.new(surface_shader, surface.inputs[2])
    nt.links.new(surface.outputs["Shader"], output.inputs["Surface"])
    return texture
