# SPDX-License-Identifier: 0BSD
"""Connect original Foundry WORLD prelight and texture bytes in Blender."""

import os
import runpy

import bpy


_pack_image = runpy.run_path(os.path.join(os.path.dirname(__file__), "source_channel_image.py"))["pack"]


def _modulation_group():
    tree = bpy.data.node_groups.new("PS2 GS WORLD modulation", "ShaderNodeTree")
    for name in ("Texture", "Prelight"):
        tree.interface.new_socket(name=name, in_out="INPUT", socket_type="NodeSocketColor")
    tree.interface.new_socket(name="Emission", in_out="OUTPUT", socket_type="NodeSocketColor")

    inputs = tree.nodes.new("NodeGroupInput")
    inputs.location = (-420, 0)
    components = {}
    for row, name in enumerate(("Texture", "Prelight")):
        split = tree.nodes.new("ShaderNodeSeparateColor")
        split.location = (-220, -180 * row)
        tree.links.new(inputs.outputs[name], split.inputs["Color"])
        components[name] = split.outputs
    combine = tree.nodes.new("ShaderNodeCombineColor")
    combine.location = (1760, 0)
    output = tree.nodes.new("NodeGroupOutput")
    output.location = (1960, 0)
    tree.links.new(combine.outputs["Color"], output.inputs["Emission"])

    def math_node(operation, label, column, row, *values):
        node = tree.nodes.new("ShaderNodeMath")
        node.operation = operation
        node.label = label
        node.location = (180 * column, -250 * row)
        for index, value in enumerate(values):
            if isinstance(value, (int, float)):
                node.inputs[index].default_value = value
            else:
                tree.links.new(value, node.inputs[index])
        return node.outputs[0]

    for row, channel in enumerate(("Red", "Green", "Blue")):
        texel, prelight = components["Texture"][channel], components["Prelight"][channel]
        product = math_node("MULTIPLY", "Texture × prelight", 0, row, texel, prelight)
        scaled = math_node("MULTIPLY", "Byte product ÷ 128", 1, row, product, 255 * 255 / 128)
        truncated = math_node("FLOOR", "Truncate byte", 2, row, scaled)
        encoded = math_node("MULTIPLY", "Normalize and saturate", 3, row, truncated, 1 / 255)
        encoded.node.use_clamp = True

        # Display bytes become scene-linear emission before Blender's view transform.
        low = math_node("DIVIDE", "Linear segment", 4, row, encoded, 12.92)
        base = math_node("MULTIPLY_ADD", "sRGB curve base", 4, row + 3, encoded, 1 / 1.055, 0.055 / 1.055)
        high = math_node("POWER", "sRGB curve", 5, row + 3, base, 2.4)
        high_mask = math_node("GREATER_THAN", "Above sRGB breakpoint", 5, row, encoded, 0.04045)
        delta = math_node("SUBTRACT", "Curve minus linear", 6, row, high, low)
        linear = math_node("MULTIPLY_ADD", "Select transfer segment", 7, row, delta, high_mask, low)
        tree.links.new(linear, combine.inputs[channel])
    return tree


class Materials:
    def __init__(self, read_image, vertex_layer):
        self._read_image = read_image
        self._vertex_layer = vertex_layer
        self._images = {}
        self._modulate = _modulation_group()

    def apply(self, material, source, double_sided):
        path = source["PngPath"]
        if path not in self._images:
            self._images[path] = _pack_image(self._read_image(path), source["TextureName"])

        tree = material.node_tree
        tree.nodes.clear()
        uv = tree.nodes.new("ShaderNodeUVMap")
        uv.uv_map = "UVMap"
        uv.location = (-640, 180)
        texture = tree.nodes.new("ShaderNodeTexImage")
        texture.image = self._images[path]
        texture.label = "Original GS texture bytes"
        texture.extension = "EXTEND" if source["Clamp"] else "REPEAT"
        texture.interpolation = "Closest" if source["Nearest"] else "Linear"
        texture.location = (-440, 180)
        tree.links.new(uv.outputs["UV"], texture.inputs["Vector"])

        prelight = tree.nodes.new("ShaderNodeVertexColor")
        prelight.layer_name = self._vertex_layer
        prelight.label = "Original WORLD prelight"
        prelight.location = (-410, -120)
        modulate = tree.nodes.new("ShaderNodeGroup")
        modulate.node_tree = self._modulate
        modulate.location = (-120, 120)
        tree.links.new(texture.outputs["Color"], modulate.inputs["Texture"])
        tree.links.new(prelight.outputs["Color"], modulate.inputs["Prelight"])

        emission = tree.nodes.new("ShaderNodeEmission")
        emission.location = (120, 120)
        tree.links.new(modulate.outputs["Emission"], emission.inputs["Color"])
        output = tree.nodes.new("ShaderNodeOutputMaterial")
        output.location = (340, 120)
        tree.links.new(emission.outputs["Emission"], output.inputs["Surface"])
        material.use_backface_culling = not double_sided
        material["neversoft_viewport_blend_hint"] = "opaque"
        material["neversoft_world_rgb"] = "gs_modulate"
        material["neversoft_texture_name"] = source["TextureName"]
        wrap = "ClampToEdge" if source["Clamp"] else "Repeat"
        material["neversoft_texture_wrap_u"] = wrap
        material["neversoft_texture_wrap_v"] = wrap
