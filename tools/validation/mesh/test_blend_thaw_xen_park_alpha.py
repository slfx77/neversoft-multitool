# SPDX-License-Identifier: 0BSD
"""Run with blender -b --factory-startup --python-exit-code 1 --python this.py."""

import json
import math
from pathlib import Path
import runpy
import tempfile

import bpy


importer = Path(__file__).resolve().parents[3] / "src/NeversoftMultitool/BlenderExporter/import_package.py"
make_materials = runpy.run_path(str(importer))["_make_materials"]
metadata = [{"kind": "thaw_xen_v3_material", "checksum": 0x12345678}]
cutoff = 96 / 255


def check_materials():
    for mode in ("Mask", "Blend", "Opaque"):
        material = bpy.data.materials[mode]
        nodes = material.node_tree.nodes
        assert json.loads(material["neversoft_native_metadata"]) == metadata
        assert material["neversoft_viewport_blend_hint"] == mode.lower()
        if mode == "Opaque":
            assert "STANDARD_UNLIT_SURFACE" not in nodes
            assert any(node.type == "BSDF_PRINCIPLED" for node in nodes)
            continue

        prefix = "STANDARD_UNLIT_"
        surface = nodes[prefix + "SURFACE"]
        assert nodes[prefix + "OUTPUT"].inputs["Surface"].links[0].from_node == surface
        assert surface.inputs[1].links[0].from_node.type == "BSDF_TRANSPARENT"
        alpha = nodes[prefix + "TEXTURE_ALPHA"]
        texture = nodes[prefix + "TEXTURE"]
        assert alpha.inputs[1].links[0].from_socket == texture.outputs["Alpha"]
        assert texture.image.packed_file is not None and texture.image.packed_file.size > 0
        assert all(math.isclose(a, 64 / 255, abs_tol=1e-5) for a in texture.image.pixels[:][3::4])
        base = alpha.inputs[0].links[0].from_node
        assert base.inputs[0].links[0].from_socket == nodes[prefix + "VERTEX_COLOR"].outputs["Alpha"]
        assert base.inputs[1].default_value == 0.75
        if mode == "Mask":
            test = nodes[prefix + "ALPHA_TEST"]
            assert test.operation == "LESS_THAN" and test.inputs[0].links[0].from_node == alpha
            assert math.isclose(test.inputs[1].default_value, cutoff, abs_tol=1e-7)
            coverage = surface.inputs[0].links[0].from_node
            assert coverage.operation == "SUBTRACT" and coverage.inputs[0].default_value == 1.0
            assert coverage.inputs[1].links[0].from_node == test
            assert material.surface_render_method == "DITHERED"
        else:
            assert surface.inputs[0].links[0].from_node == alpha
            assert material.surface_render_method == "BLENDED"


with tempfile.TemporaryDirectory() as output:
    directory = Path(output)
    # Uniform alpha with different RGB catches accidental luminance-as-coverage.
    (directory / "tex.rgba").write_bytes(bytes([0, 0, 0, 64, 255, 255, 255, 64]))
    manifest = {
        "SourceKind": "XbxScene",
        "Textures": [{"Name": "card", "Width": 2, "Height": 1, "RgbaPath": "tex.rgba"}],
        "Materials": [{"Name": mode, "AlphaMode": mode, "AlphaCutoff": cutoff, "TextureIndex": 0,
                       "BaseColor": [1, 1, 1, 0.75], "Unlit": True, "NativeMetadata": metadata}
                      for mode in ("Mask", "Blend", "Opaque")],
    }
    for material in make_materials(manifest, None, output):
        material.use_fake_user = True
    check_materials()
    path = str(directory / "materials.blend")
    bpy.ops.wm.save_as_mainfile(filepath=path)
    bpy.ops.wm.open_mainfile(filepath=path)
    check_materials()
    print("Verified saved THAW Xen mask cutoff, blend alpha chain, and opaque control.")
