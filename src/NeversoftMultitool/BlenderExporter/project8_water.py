# SPDX-License-Identifier: 0BSD
"""Supplied-time inspection surface for the retail Cartoon Water technique 1."""

import os
import runpy

from mathutils import Vector


_DIR = os.path.dirname(__file__)
_CONTROLS = runpy.run_path(os.path.join(_DIR, "project8_shader_controls.py"))
_CUBE_GROUP = runpy.run_path(os.path.join(_DIR, "ps3_cube_sampler.py"))["make_group"]


def apply(material, source, frame):
    tree = material.node_tree
    params = source["Parameters"]
    basis = source["InspectionBasis"]
    samplers = [node for node in tree.nodes if node.parent == frame and node.type == "TEX_IMAGE"]
    by_unit = {node["texture_unit"]: node for node in samplers if "cube_face" not in node}
    cube_faces = {node["cube_face"]: node.image for node in samplers if "cube_face" in node}
    cube = _CUBE_GROUP("Project 8 PS3 reflection cube", cube_faces)

    def node(kind, label, x, y):
        result = tree.nodes.new(kind)
        result.name = result.label = label
        result.location = (x, y)
        return result

    def set_input(target, value):
        if isinstance(value, (int, float, tuple, Vector)):
            target.default_value = value
        else:
            tree.links.new(value, target)

    def scalar(operation, label, x, y, *values):
        result = node("ShaderNodeMath", label, x, y)
        result.operation = operation
        for i, value in enumerate(values):
            set_input(result.inputs[i], value)
        return result.outputs[0]

    def vector(operation, label, x, y, a, b=None, *, c=None, scale=None):
        result = node("ShaderNodeVectorMath", label, x, y)
        result.operation = operation
        set_input(result.inputs[0], a)
        if b is not None:
            set_input(result.inputs[1], b)
        if c is not None:
            set_input(result.inputs[2], c)
        if scale is not None:
            set_input(result.inputs[3], scale)
        return result.outputs["Value" if operation == "DOT_PRODUCT" else "Vector"]

    def vector_components(label, x, y, *values):
        result = node("ShaderNodeCombineXYZ", label, x, y)
        for i, value in enumerate(values):
            set_input(result.inputs[i], value)
        return result.outputs["Vector"]

    clock = node("ShaderNodeValue", "Shader Time (g_Time.x)", 0, 620)
    _CONTROLS["bind_shader_time"](clock.outputs["Value"])
    shader_set = node("ShaderNodeValue", "ShaderSet", 0, -1120)
    _CONTROLS["bind_scene_value"](shader_set.outputs["Value"], "Project 8 Water Shader Set", 0,
                                  "Supplied retail Water ShaderSet. The program default is 0. Value 2 outputs black.")
    uv = node("ShaderNodeUVMap", "Original UV0", 0, 370)
    uv.uv_map = "UVMap"
    coords = uv.outputs["UV"]
    for texture in by_unit.values():
        texture.extension = "REPEAT"
        texture.interpolation = "Linear"
    tree.links.new(coords, by_unit[0].inputs["Vector"])
    blend_map = node("ShaderNodeSeparateColor", "Blend map channels", 220, 370)
    tree.links.new(by_unit[0].outputs["Color"], blend_map.inputs["Color"])

    def normal_layer(label, index, unit, channels, row):
        color = blend_map.outputs
        offset = vector_components(label + " blend map offset", 410, row, color[channels[0]], color[channels[1]])
        signed_offset = vector("MULTIPLY_ADD", label + " signed offset", 600, row, offset, (2.0, 2.0, 1.0),
                               c=(-1.0, -1.0, 0.0))
        movement = tuple(params[f"m_Velocity{index}"][:2]) + (0.0,)
        scroll = vector("SCALE", label + " time offset", 410, row - 210, movement, scale=clock.outputs["Value"])
        scaled_offset = vector("SCALE", label + " offset scale", 790, row, signed_offset,
                               scale=params["m_normalMapOffsetScale"][0])
        moving_uv = vector("ADD", label + " scrolling UV", 600, row - 210, coords, scroll)
        sample_uv = vector("ADD", label + " sampled UV", 980, row, moving_uv, scaled_offset)
        texture = by_unit[unit]
        tree.links.new(sample_uv, texture.inputs["Vector"])
        decoded = node("ShaderNodeSeparateColor", label + " green", 1170, row)
        tree.links.new(texture.outputs["Color"], decoded.inputs["Color"])
        x = scalar("MULTIPLY_ADD", label + " normal X from alpha", 1360, row, texture.outputs["Alpha"], 2.0, -1.0)
        y = scalar("MULTIPLY_ADD", label + " normal Y from green", 1360, row - 180,
                   decoded.outputs["Green"], 2.0, -1.0)
        xx = scalar("MULTIPLY", label + " X squared", 1550, row, x, x)
        radial = scalar("MULTIPLY_ADD", label + " XY squared", 1740, row, y, y, xx)
        height = scalar("SUBTRACT", label + " 1 minus XY squared", 1930, row, 1.0, radial)
        z = scalar("SQRT", label + " positive normal Z", 2120, row, height)
        tangent_normal = vector_components(label + " AG normal", 2310, row, x, y, z)
        direction = vector("NORMALIZE", label + " unit normal", 2500, row, tangent_normal)
        weight = params[f"m_normalMapBumpiness{index}"][0]
        weighted = vector("SCALE", label + " bumpiness", 2690, row, direction, scale=weight)
        return vector("ADD", label + " normal contribution", 2880, row, weighted, (0.0, 0.0, 1.0 - weight))

    water = normal_layer("Water", 1, 1, ("Red", "Green"), 620)
    noisy = normal_layer("Noisy", 2, 2, ("Blue", "Red"), 60)
    combined = vector("ADD", "Sum normal layers", 3070, 620, water, noisy)
    tangent_normal = vector("NORMALIZE", "Combined tangent-space normal", 3260, 620, combined)
    components = node("ShaderNodeSeparateXYZ", "Tangent basis weights", 3450, 620)
    tree.links.new(tangent_normal, components.inputs["Vector"])
    normal, binormal = Vector(basis["Normal"]), Vector(basis["Binormal"])
    tangent = normal.cross(binormal).normalized()
    tangent_term = vector("SCALE", "Original tangent", 3640, 620, tangent, scale=components.outputs["X"])
    binormal_term = vector("SCALE", "Original binormal", 3640, 410, binormal, scale=components.outputs["Y"])
    normal_term = vector("SCALE", "Original normal", 3640, 200, normal, scale=components.outputs["Z"])
    lateral = vector("ADD", "Tangent plus binormal", 3830, 620, tangent_term, binormal_term)
    surface_normal = vector("ADD", "Water normal in source axes", 4020, 620, lateral, normal_term)

    geometry = node("ShaderNodeNewGeometry", "Perspective view to eye", 3450, -80)
    to_source = node("ShaderNodeVectorTransform", "View in original object axes", 3640, -80)
    # ModelDocument water vertices remain in native XYZ. The Blender object
    # matrix performs the Y-up to Z-up rotation, so undo it for the view ray.
    to_source.vector_type = "VECTOR"
    to_source.convert_from = "WORLD"
    to_source.convert_to = "OBJECT"
    tree.links.new(geometry.outputs["Incoming"], to_source.inputs["Vector"])
    view = vector("NORMALIZE", "Direction to eye", 3830, -80, to_source.outputs["Vector"])
    incident = vector("SCALE", "Incident direction", 4020, -80, view, scale=-1.0)
    reflected = vector("REFLECT", "Reflected ray", 4210, 620, incident, surface_normal)
    refracted = vector("REFRACT", "Refracted ray", 4210, 390, incident, surface_normal,
                       scale=params["m_indexOfRefraction"][0])
    dot = vector("DOT_PRODUCT", "Normal dot view", 4210, -80, surface_normal, view)
    magnitude = scalar("ABSOLUTE", "Absolute normal dot view", 4400, -80, dot)
    powered = scalar("POWER", "Fresnel power", 4590, -80, magnitude, params["m_fresnelPower"][0])
    fresnel = scalar("MULTIPLY", "Refraction weight", 4780, -80, powered, params["m_fresnelAmount"][0])

    def cube_sample(label, direction, row):
        sampler = node("ShaderNodeGroup", label, 4400, row)
        sampler.node_tree = cube
        tree.links.new(direction, sampler.inputs["Direction"])
        return sampler.outputs["Color"]

    reflection = cube_sample("Sample authored reflection", reflected, 620)
    refraction = cube_sample("Sample authored refraction", refracted, 390)
    mix = node("ShaderNodeMixRGB", "Reflection and refraction", 4970, 620)
    for target, value in zip(mix.inputs, (fresnel, reflection, refraction)):
        tree.links.new(value, target)
    below = scalar("LESS_THAN", "ShaderSet below 2", 4590, -330, shader_set.outputs["Value"], 2.0)
    above = scalar("GREATER_THAN", "ShaderSet above 2", 4590, -525, shader_set.outputs["Value"], 2.0)
    visible = scalar("MAXIMUM", "Water RGB write", 4970, -330, below, above)
    # m_envMapIntensity is exactly 1 for this qualified draw, so the local
    # tint and direct-light term cancels algebraically. The original alpha is 1.
    emission = node("ShaderNodeEmission", "Cartoon Water inspection", 5160, 620)
    tree.links.new(mix.outputs["Color"], emission.inputs["Color"])
    tree.links.new(visible, emission.inputs["Strength"])
    output = next(node for node in tree.nodes if node.type == "OUTPUT_MATERIAL" and node.is_active_output)
    tree.links.new(emission.outputs["Emission"], output.inputs["Surface"])
    output.location = (5350, 620)
