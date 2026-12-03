# SPDX-License-Identifier: 0BSD
"""Editable diffuse animation for the retail Project 8 PS3 Wibbler technique 2."""

import os
import runpy

_PACK = runpy.run_path(os.path.join(os.path.dirname(__file__), "source_channel_image.py"))["pack"]
_BIND_SHADER_TIME = runpy.run_path(os.path.join(os.path.dirname(__file__), "project8_shader_controls.py"))[
    "bind_shader_time"]


def apply(material, source, read_bytes, image_cache, color_layer, double_sided):
    tree = material.node_tree
    tree.nodes.clear()

    def node(kind, name, x, y):
        result = tree.nodes.new(kind)
        result.name = result.label = name
        result.location = (x, y)
        return result

    def math(operation, name, x, y, *values):
        result = node("ShaderNodeMath", name, x, y)
        result.operation = operation
        for index, value in enumerate(values):
            if isinstance(value, (int, float)):
                result.inputs[index].default_value = value
            else:
                tree.links.new(value, result.inputs[index])
        return result.outputs[0]

    clock = node("ShaderNodeValue", "Shader Time (g_Time.x)", -210, 260)
    clock_value = clock.outputs["Value"]
    _BIND_SHADER_TIME(clock_value)

    def offset(component, row, parameters):
        velocity, amplitude, frequency, phase = parameters
        phase_at_time = math("MULTIPLY_ADD", component + " frequency and phase", 0, row,
                             clock_value, frequency, phase)
        wave = math("SINE", component + " sine", 190, row, phase_at_time)
        scroll = math("MULTIPLY", component + " velocity", 190, row - 195, clock_value, velocity)
        raw = math("MULTIPLY_ADD", component + " offset", 380, row, wave, amplitude, scroll)
        sign = math("SIGN", component + " sign", 570, row - 195, raw)
        magnitude = math("ABSOLUTE", component + " magnitude", 570, row, raw)
        periods = math("MULTIPLY", component + " periods", 760, row, magnitude, 0.125)
        fraction = math("FRACT", component + " remaining period", 950, row, periods)
        signed = math("MULTIPLY", component + " signed period", 1140, row, fraction, sign)
        return math("MULTIPLY", component + " wrapped offset", 1330, row, signed, 8.0)

    parameters = source["Parameters"]
    delta = node("ShaderNodeCombineXYZ", "Wibbler UV offset", 1520, 260)
    tree.links.new(offset("U", 260, parameters[:4]), delta.inputs["X"])
    # The package flips V back on mesh import, so this socket uses the original sign.
    tree.links.new(offset("V", -150, parameters[4:]), delta.inputs["Y"])
    uv1 = node("ShaderNodeUVMap", "Diffuse UV1", 1520, 55)
    uv1.uv_map = "Wibbler UV1"
    shifted = node("ShaderNodeVectorMath", "Animated diffuse UV", 1710, 260)
    shifted.operation = "ADD"
    tree.links.new(uv1.outputs["UV"], shifted.inputs[0])
    tree.links.new(delta.outputs["Vector"], shifted.inputs[1])
    uv2 = node("ShaderNodeUVMap", "Mask UV2", 1710, -105)
    uv2.uv_map = "Wibbler UV2"

    def sampler(sampler_source, colorspace, coordinates, y):
        checksum = sampler_source["Checksum"]
        key = (checksum, colorspace)
        if key not in image_cache:
            label = f"Project 8 PS3 {checksum} {colorspace}"
            image_cache[key] = _PACK(read_bytes(sampler_source["PngPath"]), label, colorspace)
        texture = node("ShaderNodeTexImage", sampler_source["Name"], 1920, y)
        texture.image = image_cache[key]
        # The original address/filter register writes are still unverified.
        texture.extension = "REPEAT"
        texture.interpolation = "Linear"
        tree.links.new(coordinates, texture.inputs["Vector"])
        return texture

    diffuse = sampler(source["Diffuse"], "sRGB", shifted.outputs["Vector"], 330)
    mask = sampler(source["Mask"], "Non-Color", uv2.outputs["UV"], -105)
    red = node("ShaderNodeSeparateColor", "Mask red", 2210, -105)
    tree.links.new(mask.outputs["Color"], red.inputs["Color"])
    vertex = node("ShaderNodeVertexColor", "Authored vertex RGBA", 1920, -435)
    vertex.layer_name = color_layer
    color = node("ShaderNodeVectorMath", "Diffuse × vertex RGB", 2210, 330)
    color.operation = "MULTIPLY"
    tree.links.new(diffuse.outputs["Color"], color.inputs[0])
    tree.links.new(vertex.outputs["Color"], color.inputs[1])
    vertex_alpha = math("MULTIPLY", "Diffuse × vertex alpha", 2210, 130,
                        diffuse.outputs["Alpha"], vertex.outputs["Alpha"])
    coverage = math("MULTIPLY", "Alpha × mask red", 2410, 130, vertex_alpha, red.outputs["Red"])

    source_alpha = source.get("SourceAlpha", True)
    reference = source.get("AlphaReference", 0)
    if reference:
        # Use the same inclusive inspection edge as the qualified PS3 terrain cutouts.
        # This runs after both texture samples and the authored vertex alpha.
        hidden = math("LESS_THAN", "Below alpha reference", 2610, 130, coverage, reference / 255)
        visible = math("SUBTRACT", "Pass alpha test", 2810, 130, 1.0, hidden)
        coverage = (math("MULTIPLY", "Tested source alpha", 3010, 130, coverage, visible)
                    if source_alpha else visible)

    emission = node("ShaderNodeEmission", "Diffuse surface", 2410, 330)
    tree.links.new(color.outputs["Vector"], emission.inputs["Color"])
    transparent = node("ShaderNodeBsdfTransparent", "Background", 2410, -65)
    blend = node("ShaderNodeMixShader", "Source alpha" if source_alpha else "Cutout", 3210, 330)
    tree.links.new(coverage, blend.inputs[0])
    tree.links.new(transparent.outputs["BSDF"], blend.inputs[1])
    tree.links.new(emission.outputs["Emission"], blend.inputs[2])
    output = node("ShaderNodeOutputMaterial", "Surface", 3410, 330)
    tree.links.new(blend.outputs["Shader"], output.inputs["Surface"])
    if hasattr(material, "surface_render_method"):
        material.surface_render_method = "BLENDED" if source_alpha else "DITHERED"
    elif hasattr(material, "blend_method"):
        material.blend_method = "BLEND" if source_alpha else "HASHED"
    material.use_backface_culling = not double_sided
