# SPDX-License-Identifier: 0BSD
"""Animate the Bedroom's authored diffuse UVs using an editable g_Time.x input."""

import math
import os
import runpy


_BIND_SCENE_VALUE = runpy.run_path(os.path.join(os.path.dirname(__file__), "project8_shader_controls.py"))[
    "bind_scene_value"]


def apply(material, texture, source):
    if texture is None:
        raise ValueError("Wibble requires the original diffuse image")
    velocity = source["velocityV"]
    period = source["wrapPeriod"]
    if not math.isfinite(velocity) or period != 8:
        raise ValueError("Invalid Wibble scroll parameters")

    tree = material.node_tree

    def node(kind, name, x, y):
        result = tree.nodes.new(kind)
        result.name = result.label = name
        result.location = (texture.location.x + x, texture.location.y + y)
        return result

    def calculate(operation, name, x, y, *values):
        result = node("ShaderNodeMath", name, x, y)
        result.operation = operation
        for index, value in enumerate(values):
            if isinstance(value, (float, int)):
                result.inputs[index].default_value = value
            else:
                tree.links.new(value, result.inputs[index])
        return result.outputs[0]

    clock = node("ShaderNodeValue", "Shader Time (g_Time.x)", -1580, 0)
    _BIND_SCENE_VALUE(clock.outputs[0], "Proving Ground Shader Time", 0.0,
                      "Supplied shader clock in seconds. Keyframe this property to edit the diffuse animation.")
    scroll = calculate("MULTIPLY", "Time × vertical velocity", -1380, 0, clock.outputs[0], velocity)
    sign = calculate("SIGN", "Scroll sign", -1180, -180, scroll)
    magnitude = calculate("ABSOLUTE", "Scroll magnitude", -1180, 0, scroll)
    periods = calculate("DIVIDE", "Scroll periods", -980, 0, magnitude, period)
    fraction = calculate("FRACT", "Remaining period", -780, 0, periods)
    signed = calculate("MULTIPLY", "Signed fraction", -580, 0, fraction, sign)
    wrapped = calculate("MULTIPLY", "Wrapped V scroll", -380, 0, signed, period)
    offset = node("ShaderNodeCombineXYZ", "Diffuse V offset", -380, -200)
    tree.links.new(wrapped, offset.inputs["Y"])

    # The importer already restored the source V direction on UVMap.
    vector_input = texture.inputs["Vector"]
    if vector_input.is_linked:
        uv = vector_input.links[0].from_socket
        uv.node.location = (texture.location.x - 380, texture.location.y + 180)
    else:
        uv_map = node("ShaderNodeUVMap", "Diffuse UV1", -380, 180)
        uv_map.uv_map = "UVMap"
        uv = uv_map.outputs["UV"]
    shifted = node("ShaderNodeVectorMath", "Animated diffuse UV1", -190, 0)
    shifted.operation = "ADD"
    tree.links.new(uv, shifted.inputs[0])
    tree.links.new(offset.outputs[0], shifted.inputs[1])
    tree.links.new(shifted.outputs["Vector"], vector_input)
