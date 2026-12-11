# SPDX-License-Identifier: 0BSD
"""Run with blender -b --factory-startup --python-exit-code 1 --python this.py."""

import math
from pathlib import Path
import runpy
import struct
import tempfile

import bpy


importer = Path(__file__).resolve().parents[3] / "src/NeversoftMultitool/BlenderExporter/import_package.py"
make_materials = runpy.run_path(str(importer))["_make_materials"]
cutout_name = "mat_407CD7F7"
cutoff = 50 / 255
tint = struct.unpack(">f", bytes.fromhex("3F0B8B8C"))[0]
metadata = [{"kind": "p8_ps3_park_material", "checksum": 0x407CD7F7, "pass0ColorProjected": True,
             "pass0ColorParameter": "m_psPass0MaterialColor"}]


def check_materials():
    cutout = bpy.data.materials[cutout_name]
    nodes = cutout.node_tree.nodes
    prefix = "STANDARD_UNLIT_"
    texture = nodes[prefix + "TEXTURE"]
    assert texture.image.packed_file is not None
    assert texture.interpolation == "Closest"
    alpha = nodes[prefix + "TEXTURE_ALPHA"]
    assert alpha.inputs[1].links[0].from_socket == texture.outputs["Alpha"]
    base = nodes[prefix + "BASE_ALPHA"]
    assert alpha.inputs[0].links[0].from_socket == base.outputs["Value"]
    assert base.inputs[1].default_value == 1.0
    test = nodes[prefix + "ALPHA_TEST"]
    assert test.operation == "GREATER_THAN"
    assert test.inputs[0].links[0].from_socket == alpha.outputs["Value"]
    assert math.isclose(test.inputs[1].default_value, cutoff, abs_tol=1e-7)
    assert nodes[prefix + "SURFACE"].inputs[0].links[0].from_node == test
    assert cutout.surface_render_method == "DITHERED"

    base_color = nodes[prefix + "BASE_COLOR"]
    assert tuple(base_color.inputs["Color2"].default_value) == (tint, tint, tint, 1.0)
    modulation = nodes[prefix + "MODULATE_COLOR"]
    assert modulation.inputs["Color1"].links[0].from_node == base_color
    assert modulation.inputs["Color2"].links[0].from_socket == texture.outputs["Color"]
    assert nodes[prefix + "EMISSION"].inputs["Color"].links[0].from_node == modulation

    decal = bpy.data.materials["mat_923A179D"]
    nodes = decal.node_tree.nodes
    test = nodes[prefix + "ALPHA_TEST"]
    assert test.operation == "GREATER_THAN"
    assert math.isclose(test.inputs[1].default_value, 55 / 255, abs_tol=1e-7)
    assert test.inputs[0].links[0].from_node == nodes[prefix + "TEXTURE_ALPHA"]
    tested_alpha = nodes[prefix + "TESTED_ALPHA"]
    assert tested_alpha.operation == "MULTIPLY"
    assert tested_alpha.inputs[0].links[0].from_node == nodes[prefix + "TEXTURE_ALPHA"]
    assert tested_alpha.inputs[1].links[0].from_node == test
    assert nodes[prefix + "SURFACE"].inputs[0].links[0].from_node == tested_alpha

    opaque = bpy.data.materials["Opaque control"]
    assert opaque["neversoft_viewport_blend_hint"] == "opaque"
    assert prefix + "ALPHA_TEST" not in opaque.node_tree.nodes
    assert any(node.label == "m_psPass0MaterialColor" for node in opaque.node_tree.nodes)
    opaque_texture, = (node for node in opaque.node_tree.nodes if node.type == "TEX_IMAGE")
    assert opaque_texture.interpolation == "Closest"

    light = bpy.data.materials["Skate Shop light"]
    assert light.surface_render_method == "BLENDED"
    nodes = {node.label: node for node in light.node_tree.nodes}
    assert nodes["Light diffuse"].interpolation == "Closest" and nodes["Light diffuse"].image.packed_file
    composite = nodes["Add source light"]
    assert nodes["Surface"].inputs["Surface"].links[0].from_node == composite
    assert composite.inputs[0].links[0].from_node == nodes["Background transmission"]
    assert tuple(nodes["Background transmission"].inputs["Color"].default_value) == (1.0, 1.0, 1.0, 1.0)
    assert composite.inputs[1].links[0].from_node == nodes["Source light"]
    assert nodes["Source light"].inputs["Strength"].links[0].from_node == nodes["Material alpha"]
    assert nodes["Texture × vertex alpha"].inputs[0].links[0].from_socket == nodes["Light diffuse"].outputs["Alpha"]


with tempfile.TemporaryDirectory() as output:
    directory = Path(output)
    # Bracket the retail reference without shipping a game texture.
    (directory / "cutout.rgba").write_bytes(bytes([255, 255, 255, 49, 255, 255, 255, 50]))
    manifest = {
        "SourceKind": "XbxScene",
        "Textures": [{"Name": "Slums window", "NativeChecksum": 0xD0C008BE,
                      "Width": 2, "Height": 1, "RgbaPath": "cutout.rgba", "NearestFilter": True}],
        "Materials": [{"Name": name, "AlphaMode": mode, "AlphaCutoff": cutoff, "TextureIndex": 0,
                       "BaseColor": [tint, tint, tint, 1.0], "Unlit": True, "NativeMetadata": metadata}
                      for name, mode in ((cutout_name, "Mask"), ("Opaque control", "Opaque"))],
    }
    manifest["Materials"].append({
        "Name": "mat_923A179D", "AlphaMode": "Blend", "AlphaCutoff": 55 / 255, "TextureIndex": 0,
        "BaseColor": [178 / 255, 178 / 255, 178 / 255, 1], "Unlit": True,
        "NativeMetadata": [{"kind": "p8_ps3_park_material", "checksum": 0x923A179D,
                            "inspectionBlend": "source_alpha", "alphaReference": 55}],
    })
    manifest["Materials"].append({
        "Name": "Skate Shop light", "AlphaMode": "Opaque", "TextureIndex": 0,
        "BaseColor": [0.75, 0.75, 0.75, 0.5], "Unlit": True,
        "NativeMetadata": [{"kind": "p8_ps3_park_material", "checksum": 0xF9067CA7,
                            "inspectionBlend": "source_alpha_additive"}],
    })
    for material in make_materials(manifest, None, output):
        material.use_fake_user = True
    check_materials()
    path = str(directory / "materials.blend")
    bpy.ops.wm.save_as_mainfile(filepath=path)
    bpy.ops.wm.open_mainfile(filepath=path)
    check_materials()
    print("Verified Project 8 PS3 strict cutout, strict tested blend, opaque sampler and additive surface after reopening.")
