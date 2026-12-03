# SPDX-License-Identifier: 0BSD
"""Preserve the original Proving Ground PS3 skin words on editable face corners."""

import sys
from array import array


_LANE_NAMES = tuple(f"pg-ps3-skin-attribute-{offset:02X}" for offset in (4, 8, 12, 16, 20))


def assign(mesh, lanes, read_bytes):
    """Copy two little-endian half words per vertex to the matching Blender loops."""
    if tuple(lane["Name"] for lane in lanes) != _LANE_NAMES:
        raise ValueError("Expected all five original Proving Ground PS3 skin lanes.")

    loop_vertices = array("i", [0]) * len(mesh.loops)
    mesh.loops.foreach_get("vertex_index", loop_vertices)
    for lane in lanes:
        data = read_bytes(lane["Path"])
        if data is None or len(data) != len(mesh.vertices) * 4:
            raise ValueError(f"PS3 skin attribute {lane['Name']} does not match the vertex count.")

        words = array("H")
        words.frombytes(data)
        if sys.byteorder != "little":
            words.byteswap()
        pairs = array("i", (words[vertex * 2 + component] for vertex in loop_vertices for component in (0, 1)))
        attribute = mesh.attributes.new(name=lane["Name"], type="INT32_2D", domain="CORNER")
        if attribute.name != lane["Name"]:
            raise ValueError(f"Duplicate PS3 skin attribute {lane['Name']}.")
        attribute.data.foreach_set("value", pairs)
