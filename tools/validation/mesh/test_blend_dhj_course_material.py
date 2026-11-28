# SPDX-License-Identifier: 0BSD
"""Run with blender -b cn_01.blend --python-exit-code 1 --python this.py -- <original Contents>."""

import json
from pathlib import Path
import struct
import sys

import bpy
import numpy as np


def pixels(image):
    result = np.empty(len(image.pixels), dtype=np.float32)
    image.pixels.foreach_get(result)
    return result.reshape((-1, 4))


source = Path(sys.argv[sys.argv.index("--") + 1]) / "data/3d/terrain_4000_.bmp"
atlas = source.read_bytes()
offset = struct.unpack_from("<I", atlas, 10)[0]
assert struct.unpack_from("<iiHHI", atlas, 18) == (256, 256, 1, 8, 0)
# Both the positive-height, 256-pixel-wide BMP and Blender's pixels start with the bottom row.
indices = np.frombuffer(atlas, dtype=np.uint8, count=256 * 256, offset=offset)
assert 0 < np.count_nonzero(indices == 0) < len(indices)
reference = pixels(bpy.data.images.load(str(source.resolve()), check_existing=False))
metadata = json.loads(bpy.context.scene["neversoft_native_metadata"])
assert any(item["kind"] == "dhj_level_composition" for item in metadata)

wall = bpy.data.objects["placement_0004_cn_so_0500_"].active_material
tree = bpy.data.objects["placement_0006_cn_e01tr_0110_"].active_material
assert wall.name.endswith("__mbac_flags_0020") and tree.name.endswith("__mbac_flags_0001")
wall_nodes = wall.node_tree.nodes
shader = next(node for node in wall_nodes if node.type == 'BSDF_PRINCIPLED')
surface = next(node for node in wall_nodes if node.type == 'OUTPUT_MATERIAL')
assert surface.inputs["Surface"].links[0].from_node == shader
assert not shader.inputs["Alpha"].is_linked and shader.inputs["Alpha"].default_value == 1
for material, opaque in ((wall, True), (tree, False)):
    texture = next(node for node in material.node_tree.nodes if node.type == 'TEX_IMAGE')
    assert texture.image.packed_file and tuple(texture.image.size) == (256, 256)
    assert texture.interpolation == 'Closest' and texture.extension == 'EXTEND'
    rgba = pixels(texture.image)
    assert np.array_equal(rgba[:, :3], reference[:, :3])
    assert np.all(rgba[:, 3] == (1 if opaque else indices != 0))
print("Great Wall lit masonry and keyed foliage match the retail atlas at all 65,536 texels.")
