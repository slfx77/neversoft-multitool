# SPDX-License-Identifier: 0BSD
"""Sample the six original PS3 cubemap faces in source coordinates."""

import bpy


_FACES = ("+X", "-X", "+Y", "-Y", "+Z", "-Z")


def make_group(name, faces):
    """Build a reusable mip-zero sampler from a face-label to image mapping."""
    images = tuple(faces[face] for face in _FACES)
    if any(image is None for image in images):
        raise ValueError("The PS3 cube sampler requires all six source images.")

    tree = bpy.data.node_groups.new(name, "ShaderNodeTree")
    direction = tree.interface.new_socket(name="Direction", in_out="INPUT", socket_type="NodeSocketVector")
    direction.default_value = (0.0, 1.0, 0.0)
    tree.interface.new_socket(name="Color", in_out="OUTPUT", socket_type="NodeSocketColor")

    def node(kind, label, x, y):
        result = tree.nodes.new(kind)
        result.name = result.label = label
        result.location = (x, y)
        return result

    def math(operation, label, x, y, *values):
        result = node("ShaderNodeMath", label, x, y)
        result.operation = operation
        for index, value in enumerate(values):
            if isinstance(value, (int, float)):
                result.inputs[index].default_value = value
            else:
                tree.links.new(value, result.inputs[index])
        return result.outputs[0]

    def mix(label, x, y, factor, first, second):
        result = node("ShaderNodeMixRGB", label, x, y)
        result.blend_type = "MIX"
        tree.links.new(factor, result.inputs[0])
        tree.links.new(first, result.inputs[1])
        tree.links.new(second, result.inputs[2])
        return result.outputs[0]

    axes = ("X", "Y", "Z")
    inputs = node("NodeGroupInput", "Source direction", 0, 1000)
    vector = inputs.outputs["Direction"]
    components = node("ShaderNodeSeparateXYZ", "Source axes", 210, 1000)
    tree.links.new(vector, components.inputs["Vector"])

    ax, ay, az = (math("ABSOLUTE", "Absolute " + axis, 410, 1000 - index * 195,
                       components.outputs[axis]) for index, axis in enumerate(axes))
    xy = math("MAXIMUM", "Largest X or Y", 620, 1000, ax, ay)
    major = math("MAXIMUM", "Largest axis", 810, 1000, xy, az)
    scale = math("DIVIDE", "Half inverse axis", 1010, 1000, 0.5, major)
    projected = node("ShaderNodeVectorMath", "Half projected direction", 1210, 1000)
    projected.operation = "SCALE"
    tree.links.new(vector, projected.inputs[0])
    tree.links.new(scale, projected.inputs["Scale"])
    half = node("ShaderNodeSeparateXYZ", "Projected axes", 1420, 1000)
    tree.links.new(projected.outputs["Vector"], half.inputs["Vector"])
    x, y, z = (half.outputs[axis] for axis in axes)

    # The exported PNG starts at the original RSX top row. Blender's V=1 reads that row.
    xp = math("ADD", "0.5 + X", 1620, 1000, 0.5, x)
    xn = math("SUBTRACT", "0.5 - X", 1620, 805, 0.5, x)
    yp = math("ADD", "0.5 + Y", 1620, 610, 0.5, y)
    zp = math("ADD", "0.5 + Z", 1620, 415, 0.5, z)
    zn = math("SUBTRACT", "0.5 - Z", 1620, 220, 0.5, z)
    projections = ((zn, yp), (zp, yp), (xp, zn), (xp, zp), (xp, yp), (xn, yp))
    colors = []
    for index, (face, image, (u, v)) in enumerate(zip(_FACES, images, projections, strict=True)):
        row = 1000 - index * 370
        uv = node("ShaderNodeCombineXYZ", face + " UV", 1820, row)
        tree.links.new(u, uv.inputs["X"])
        tree.links.new(v, uv.inputs["Y"])
        texture = node("ShaderNodeTexImage", face, 2030, row)
        texture.image = image
        texture.projection = "FLAT"
        texture.interpolation = "Linear"
        texture.extension = "EXTEND"
        tree.links.new(uv.outputs["Vector"], texture.inputs["Vector"])
        colors.append(texture.outputs["Color"])

    axis_colors = []
    for index, axis in enumerate(axes):
        row = 1000 - index * 740
        negative = math("LESS_THAN", "Negative " + axis, 2330, row, components.outputs[axis], 0.0)
        axis_colors.append(mix(axis + " face", 2540, row, negative, colors[index * 2], colors[index * 2 + 1]))

    # Strict comparisons give X priority over Y and both priority over Z at equal magnitudes.
    use_y = math("LESS_THAN", "Y wins over X", 2540, 800, ax, ay)
    use_z = math("LESS_THAN", "Z wins over X and Y", 2540, 605, xy, az)
    color_xy = mix("X or Y face", 2750, 1000, use_y, axis_colors[0], axis_colors[1])
    color = mix("Dominant face", 2960, 1000, use_z, color_xy, axis_colors[2])
    output = node("NodeGroupOutput", "Cube color", 3170, 1000)
    tree.links.new(color, output.inputs["Color"])
    return tree
