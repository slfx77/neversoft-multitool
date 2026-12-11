# SPDX-License-Identifier: 0BSD
"""Run with blender -b --factory-startup --python-exit-code 1 --python this.py."""

import math
from pathlib import Path
import runpy
import tempfile

import bpy


importer = Path(__file__).resolve().parents[3] / "src/NeversoftMultitool/BlenderExporter/import_package.py"
make_materials = runpy.run_path(str(importer))["_make_materials"]
prefix = "STANDARD_UNLIT_"


def entry(name, mode, reference=None, *, xbox=False):
    marker = {"kind": "p8_xen_skin_alpha" if xbox else "p8_ps3_skin_alpha", "alphaTestEnabled": reference is not None, "cutoffByte": reference or 0}
    return {"Name": name, "AlphaMode": mode, "AlphaCutoff": (reference or 0) / 255,
            "TextureIndex": 0, "Unlit": True, "BaseColor": [0.8, 0.9, 1, 0.25],
            "NativeMetadata": [] if name == "Unmarked" else [marker]}


def proving_ground_hair(name, mode, reference):
    original = entry(name, mode, reference)
    original["NativeMetadata"][0]["kind"] = "pg_ps3_hair_alpha"
    original["BaseColor"][3] = 1.0
    return original


def check_materials():
    for name in ("Masked", "Transparent", "CutAndBlend", "ZeroCutoff", "Unmarked", "XboxHair", "XboxCutout"):
        mat = bpy.data.materials[name]
        nodes = mat.node_tree.nodes
        texture = nodes[prefix + "TEXTURE"]
        alpha = texture.outputs["Alpha"]
        fac = nodes[prefix + "SURFACE"].inputs[0].links[0].from_socket
        assert texture.image.packed_file and texture.interpolation == "Linear"
        masked = name in ("Masked", "XboxCutout")
        assert mat.surface_render_method == ("DITHERED" if masked else "BLENDED")
        if name == "Unmarked":
            assert fac.node == nodes[prefix + "TEXTURE_ALPHA"]
            assert nodes[prefix + "BASE_ALPHA"].inputs[1].default_value == 0.25
            continue
        assert prefix + "BASE_ALPHA" not in nodes and prefix + "TEXTURE_ALPHA" not in nodes
        assert nodes[prefix + "BASE_COLOR"].inputs["Color1"].links[0].from_node == nodes[prefix + "VERTEX_COLOR"]
        if name in ("Transparent", "ZeroCutoff", "XboxHair"):
            assert fac == alpha and prefix + "ALPHA_TEST" not in nodes
            continue
        test = nodes[prefix + "ALPHA_TEST"]
        coverage = nodes[prefix + "COVERAGE"]
        assert test.operation == "LESS_THAN" and test.inputs[0].links[0].from_socket == alpha
        cutoff = 20 if name == "XboxCutout" else 128
        assert math.isclose(test.inputs[1].default_value, cutoff / 255, abs_tol=1e-7)
        assert coverage.operation == "SUBTRACT" and coverage.inputs[0].default_value == 1
        assert coverage.inputs[1].links[0].from_node == test
        if masked:
            assert fac.node == coverage
        else:
            assert fac.node.operation == "MULTIPLY"
            assert fac.node.inputs[0].links[0].from_socket == alpha
            assert fac.node.inputs[1].links[0].from_node == coverage


def check_proving_ground():
    for name, cutoff in (("PgHairMask", 1), ("PgHairBlend", 25)):
        nodes = bpy.data.materials[name].node_tree.nodes
        alpha = nodes[prefix + "TEXTURE_ALPHA"].outputs["Value"]
        test = nodes[prefix + "ALPHA_TEST"]
        assert test.operation == "GREATER_THAN"
        assert test.inputs[0].links[0].from_socket == alpha
        assert math.isclose(test.inputs[1].default_value, cutoff / 255, abs_tol=1e-8)
        assert prefix + "COVERAGE" not in nodes
        fac = nodes[prefix + "SURFACE"].inputs[0].links[0].from_socket
        if name == "PgHairMask":
            assert fac == test.outputs["Value"]
        else:
            assert fac.node.operation == "MULTIPLY"
            assert fac.node.inputs[0].links[0].from_socket == alpha
            assert fac.node.inputs[1].links[0].from_node == test


def sample_saved_factor(directory, name, expected):
    # Read the same saved Mix Shader factor as scene-linear light, without stochastic transparency.
    material = bpy.data.materials[name]
    tree = material.node_tree
    factor = tree.nodes[prefix + "SURFACE"].inputs[0].links[0].from_socket
    emission = tree.nodes.new("ShaderNodeEmission")
    tree.links.new(factor, emission.inputs["Color"])
    tree.links.new(emission.outputs[0], tree.nodes[prefix + "OUTPUT"].inputs["Surface"])
    coordinates = [0.125, 0.25, 0.375, 0.5, 0.625]
    mesh = bpy.data.meshes.new("Alpha samples")
    mesh.from_pydata([(x + dx, y, 0) for x in range(5) for dx, y in ((0, -1), (1, -1), (1, 1), (0, 1))],
                     [], [tuple(range(4 * x, 4 * x + 4)) for x in range(5)])
    uvs = mesh.uv_layers.new(name="UVMap")
    for face, u in zip(mesh.polygons, coordinates):
        for loop in face.loop_indices:
            uvs.data[loop].uv = (u, 0.5)
    color_layer = tree.nodes[prefix + "VERTEX_COLOR"].layer_name
    colors = mesh.color_attributes.new(name=color_layer, type="FLOAT_COLOR", domain="CORNER")
    for value in colors.data:
        value.color = (1, 1, 1, 1)
    mesh.materials.append(material)
    scene = bpy.context.scene
    samples = bpy.data.objects.new("Samples", mesh)
    scene.collection.objects.link(samples)
    camera = bpy.data.cameras.new("Camera")
    camera.type = "ORTHO"
    camera.ortho_scale = 5
    scene.camera = bpy.data.objects.new("Camera", camera)
    scene.collection.objects.link(scene.camera)
    scene.camera.location = (2.5, 0, 5)
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 1
    scene.cycles.use_denoising = False
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = 50, 10, 100
    scene.render.image_settings.file_format = "OPEN_EXR"
    scene.render.image_settings.color_depth = "32"
    scene.render.filepath = str(directory / f"{name}.exr")
    bpy.ops.render.render(write_still=True)
    pixels = bpy.data.images.load(scene.render.filepath).pixels[:]
    actual = [pixels[(5 * 50 + 5 + 10 * i) * 4] for i in range(5)]
    assert all(math.isclose(a, b, abs_tol=1e-5) for a, b in zip(actual, expected)), actual
    print(name, "Blender mixed coverage in byte units:", [round(a * 255, 3) for a in actual])
    bpy.data.objects.remove(samples, do_unlink=True)
    bpy.data.objects.remove(scene.camera, do_unlink=True)


with tempfile.TemporaryDirectory() as output:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    directory = Path(output)
    image = bpy.data.images.new("Source coverage", width=4, height=1, alpha=True)
    image.pixels[:] = [v / 255 for a in (64, 128, 192, 192) for v in (32, 64, 128, a)]
    image.filepath_raw = str(directory / "coverage.png")
    image.file_format = "PNG"
    image.save()
    bpy.data.images.remove(image)
    manifest = {"SourceKind": "XbxScene",
                "Textures": [{"Name": "Coverage", "PngPath": "coverage.png"}],
                "Materials": [entry("Masked", "Mask", 128), entry("Transparent", "Blend"),
                              entry("CutAndBlend", "Blend", 128), entry("ZeroCutoff", "Blend", 0),
                              entry("XboxHair", "Blend", 0, xbox=True), entry("XboxCutout", "Mask", 20, xbox=True),
                              proving_ground_hair("PgHairMask", "Mask", 1),
                              proving_ground_hair("PgHairBlend", "Blend", 25),
                              proving_ground_hair("PgHairEquality", "Blend", 128),
                              entry("Unmarked", "Blend")]}
    for material in make_materials(manifest, None, output):
        material.use_fake_user = True
    path = str(directory / "skin.blend")
    bpy.ops.wm.save_as_mainfile(filepath=path)
    bpy.ops.wm.open_mainfile(filepath=path)
    check_materials()
    check_proving_ground()
    sample_saved_factor(directory, "CutAndBlend", [0, 0, 128 / 255, 160 / 255, 192 / 255])
    sample_saved_factor(directory, "PgHairEquality", [0, 0, 0, 160 / 255, 192 / 255])
