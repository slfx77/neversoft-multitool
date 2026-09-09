using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Scene-linear IR color storage is independent of native material metadata.
///     Saved attributes cover every material mode; pixels cover the existing
///     ordinary textured-opaque unlit route, not native rendering fidelity or the
///     independently incomplete ordinary untextured/base-factor/alpha recipes.
/// </summary>
public sealed class BlendVertexColorPrecisionTests(TestPaths paths, ITestOutputHelper testOutput)
{
    // Eevee accumulates emission at half-float precision even in a float32 EXR.
    // This is one half-float step below one, smaller than the old BYTE_COLOR
    // error for 13/15. Exact float32 attribute equality is a separate gate.
    private const float PixelTolerance = 1f / 2048f;

    private const string RenderScript = """
                                        import bpy
                                        import importlib.util
                                        import io
                                        import json
                                        import os
                                        import sys
                                        from types import SimpleNamespace
                                        import numpy as np
                                        from mathutils import Vector
                                        from bpy_extras.object_utils import world_to_camera_view

                                        importer, package_path, report_path, output = sys.argv[sys.argv.index('--') + 1:]
                                        spec = importlib.util.spec_from_file_location('actual_packaged_importer', importer)
                                        helper = importlib.util.module_from_spec(spec)
                                        spec.loader.exec_module(helper)
                                        class ColorCreationFailure(Exception):
                                            pass
                                        class FailingColorAttributes:
                                            def __init__(self):
                                                self.calls = 0
                                            def new(self, *args, **kwargs):
                                                self.calls += 1
                                                raise ColorCreationFailure('sentinel: cannot create Color')
                                        failing_attributes = FailingColorAttributes()
                                        failing_mesh = SimpleNamespace(color_attributes=failing_attributes)
                                        helper._assign_colors(failing_mesh, [])
                                        empty_colors_no_op = failing_attributes.calls == 0
                                        failure_propagated = False
                                        try:
                                            helper._assign_colors(failing_mesh, [(0.1, 0.2, 0.3, 1.0)])
                                        except ColorCreationFailure:
                                            failure_propagated = True
                                        assert empty_colors_no_op, 'Empty color input must not create an attribute'
                                        assert failure_propagated, 'Color creation failure must not silently discard all vertex colors'
                                        original_args, original_stdin = sys.argv, sys.stdin
                                        try:
                                            with open(package_path, 'rb') as package_stream:
                                                sys.argv = [importer, '--', '--stdin-zip']
                                                sys.stdin = io.TextIOWrapper(package_stream)
                                                helper.main()
                                        finally:
                                            sys.argv, sys.stdin = original_args, original_stdin

                                        bpy.ops.wm.open_mainfile(filepath=os.path.join(output, 'fixture.blend'))
                                        scene = bpy.context.scene
                                        bpy.context.view_layer.update()
                                        meshes = [obj for obj in scene.objects if obj.type == 'MESH']
                                        rows, centers = {}, {}
                                        for obj in meshes:
                                            material = obj.data.materials[0]
                                            layer = obj.data.color_attributes['Color']
                                            rows[obj.name] = {
                                                'material': material.name,
                                                'alphaMode': material.get('neversoft_alpha_mode'),
                                                'colorStorage': layer.data_type,
                                                'colorDomain': layer.domain,
                                                'vertexCount': len(obj.data.vertices),
                                                'cornerIndices': [loop.vertex_index for loop in obj.data.loops],
                                                'loopColors': [list(corner.color) for corner in layer.data],
                                                'metadata': json.loads(material.get('neversoft_native_metadata', '[]')),
                                                'hasSpecializedShader': any(node.name.startswith(('PSP_', 'JOINT_LOCAL_'))
                                                                            for node in material.node_tree.nodes)
                                            }
                                            centers[obj.name] = obj.matrix_world @ (
                                                sum((vertex.co for vertex in obj.data.vertices), Vector()) / len(obj.data.vertices))

                                        # The actual exported geometry, colors, material graphs and images stay
                                        # unchanged. Only the camera and world define this emission pixel view.
                                        for obj in list(scene.objects):
                                            if obj.type in ('CAMERA', 'LIGHT'):
                                                bpy.data.objects.remove(obj, do_unlink=True)
                                        row_count = (len(meshes) + 15) // 16
                                        camera_data = bpy.data.cameras.new('OrdinaryColorCamera')
                                        camera = bpy.data.objects.new('OrdinaryColorCamera', camera_data)
                                        scene.collection.objects.link(camera)
                                        center_z = row_count / 2.0
                                        camera.location = (8.0, -10.0, center_z)
                                        camera.rotation_euler = (Vector((8.0, 0.0, center_z)) - camera.location).to_track_quat('-Z', 'Y').to_euler()
                                        camera_data.type = 'ORTHO'
                                        camera_data.ortho_scale = row_count + .4
                                        scene.camera = camera
                                        scene.render.engine = 'BLENDER_EEVEE'
                                        scene.render.resolution_x = 16 * 48
                                        scene.render.resolution_y = row_count * 48
                                        scene.render.resolution_percentage = 100
                                        scene.render.film_transparent = False
                                        scene.render.image_settings.file_format = 'OPEN_EXR'
                                        scene.render.image_settings.color_mode = 'RGBA'
                                        scene.render.image_settings.color_depth = '32'
                                        scene.render.image_settings.exr_codec = 'ZIP'
                                        scene.view_settings.view_transform = 'Standard'
                                        scene.view_settings.look = 'None'
                                        scene.view_settings.exposure = 0
                                        scene.view_settings.gamma = 1
                                        world = bpy.data.worlds.new('OrdinaryColorWorld')
                                        world.use_nodes = True
                                        scene.world = world
                                        background = world.node_tree.nodes.get('Background')
                                        background.inputs['Strength'].default_value = 1
                                        scene.view_layers[0].use_pass_z = False
                                        for name, value in (('black', 0.0), ('gray', .25)):
                                            background.inputs['Color'].default_value = (value, value, value, 1.0)
                                            scene.render.filepath = os.path.join(output, name + '.exr')
                                            bpy.ops.render.render(write_still=True)
                                            image = bpy.data.images.load(scene.render.filepath, check_existing=False)
                                            width, height = image.size
                                            pixels = np.empty(width * height * 4, dtype=np.float32)
                                            image.pixels.foreach_get(pixels)
                                            pixels = pixels.reshape(height, width, 4)
                                            for object_name, center in centers.items():
                                                uv = world_to_camera_view(scene, camera, center)
                                                x, y = round(uv.x * width - .5), round(uv.y * height - .5)
                                                assert 4 <= x < width - 4 and 4 <= y < height - 4, (object_name, x, y)
                                                rows[object_name][name] = pixels[y-3:y+4, x-3:x+4].mean(axis=(0, 1)).tolist()
                                            bpy.data.images.remove(image)
                                        with open(report_path, 'w', encoding='utf-8') as report:
                                            json.dump({'version': bpy.app.version_string, 'engine': scene.render.engine,
                                                       'reopened': True, 'colorCreationFailurePropagated': failure_propagated,
                                                       'emptyColorsWereNoOp': empty_colors_no_op, 'objects': rows}, report, indent=2)
                                        """;

    private static readonly int[] CornerIndices = [2, 0, 1, 3, 0, 2];

    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.XbxScene)]
    public async Task Blender_UnmarkedFloatColorsSurviveReopenAndOpaqueTexturedPixels(ModelSourceKind kind)
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender) || !File.Exists(importer),
            "Set NEVERSOFT_BLENDER_HELPER and provide the packaged importer for the Blender color regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "color-f32-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained metadata-independent color evidence ({kind}): {output}");
        var cases = Cases();
        Assert.Equal(312, cases.Length);
        var materials = Materials();
        var package = Path.Combine(output, "fixture.zip");
        await using (var stream = File.Create(package))
        {
            BlendPackageWriter.Write(CreateDocument(kind, cases, materials), stream,
                Path.Combine(output, "fixture.blend"));
        }

        var script = Path.Combine(output, "render.py");
        var report = Path.Combine(output, "pixels.json");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(4));
        await File.WriteAllTextAsync(script, RenderScript, deadline.Token);
        await RunBlender(blender, importer, package, script, report, output, deadline.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, deadline.Token));
        var result = json.RootElement;
        Assert.True(result.GetProperty("reopened").GetBoolean());
        Assert.True(result.GetProperty("colorCreationFailurePropagated").GetBoolean());
        Assert.True(result.GetProperty("emptyColorsWereNoOp").GetBoolean());
        Assert.Equal("BLENDER_EEVEE", result.GetProperty("engine").GetString());
        var rows = result.GetProperty("objects");
        Assert.Equal(cases.Length, rows.EnumerateObject().Count());
        var maximumPixelError = 0f;
        var renderedCases = 0;
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var row = rows.GetProperty($"cards_{index:000}");
            var material = materials[item.MaterialIndex];
            Assert.Equal(material.Name, row.GetProperty("material").GetString());
            Assert.Equal(material.Mode.ToString(), row.GetProperty("alphaMode").GetString());
            Assert.Equal("FLOAT_COLOR", row.GetProperty("colorStorage").GetString());
            Assert.Equal("CORNER", row.GetProperty("colorDomain").GetString());
            Assert.Equal(4, row.GetProperty("vertexCount").GetInt32());
            Assert.Empty(row.GetProperty("metadata").EnumerateArray());
            Assert.False(row.GetProperty("hasSpecializedShader").GetBoolean());
            Assert.Equal(CornerIndices,
                row.GetProperty("cornerIndices").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            var colors = row.GetProperty("loopColors").EnumerateArray().ToArray();
            Assert.Equal(CornerIndices.Length, colors.Length);
            for (var corner = 0; corner < CornerIndices.Length; corner++)
            {
                // Use the independently authored index order, not the observed
                // Blender vertex mapping, to catch wrong-corner assignments.
                var expected = item.Colors[CornerIndices[corner]];
                Assert.Equal(new[] { expected.X, expected.Y, expected.Z, expected.W },
                    colors[corner].EnumerateArray().Select(value => value.GetSingle()).ToArray());
            }

            if (!item.CheckOpaquePixels)
            {
                continue;
            }

            renderedCases++;
            // An opaque white texture and unit base RGB isolate the saved
            // vertex multiplier. Fractional vertex alpha must not affect it.
            // Do not borrow PSP/joint-local product semantics for the ordinary
            // mask/blend or untextured paths: those have separate known gaps.
            var expectedRgb = new Vector3(item.Colors[0].X, item.Colors[0].Y, item.Colors[0].Z);
            foreach (var background in new[] { "black", "gray" })
            {
                var actual = row.GetProperty(background);
                var actualRgb = new Vector3(actual[0].GetSingle(), actual[1].GetSingle(), actual[2].GetSingle());
                var error = Vector3.Abs(actualRgb - expectedRgb);
                var maximum = Math.Max(error.X, Math.Max(error.Y, error.Z));
                maximumPixelError = Math.Max(maximumPixelError, maximum);
                Assert.True(maximum <= PixelTolerance,
                    $"{item.Name} on {background}: scene-linear error {maximum:R} exceeds {PixelTolerance:R}; " +
                    $"expected {expectedRgb}, observed {actualRgb}.");
                Assert.InRange(actual[3].GetSingle(), .99999f, 1.00001f);
            }
        }

        Assert.Equal(305, renderedCases);
        testOutput.WriteLine($"Exact {cases.Length * CornerIndices.Length * 4} saved float32 channels; " +
                             $"{renderedCases * 2} independent RGB samples; maximum error {maximumPixelError:R}.");
    }

    private static ColorCase[] Cases()
    {
        var cases = new List<ColorCase>();
        foreach (var denominator in new[] { 15, 31, 255 })
        {
            for (var value = 0; value <= denominator; value++)
            {
                // Each RGBA channel visits the entire independent normalized
                // source range, with nonidentical channels and fractional alpha.
                var color = new Vector4(value / (float)denominator,
                    (value + 5) % (denominator + 1) / (float)denominator,
                    (value + 11) % (denominator + 1) / (float)denominator,
                    (value + 7) % (denominator + 1) / (float)denominator);
                cases.Add(new ColorCase($"rgba_{denominator}_{value}", 0, [color, color, color, color], true));
            }
        }

        var ordinary = new Vector4(.41234568f, 13 / 15f, 17 / 31f, .37123457f);
        for (var material = 0; material < 6; material++)
        {
            cases.Add(new ColorCase($"material_{material}", material,
                [ordinary, ordinary, ordinary, ordinary], material == 0));
        }

        var signed = new Vector4(-.125f, 1.25f, 4.125f, -.375f);
        cases.Add(new ColorCase("signed_overbright", 1, [signed, signed, signed, signed]));
        cases.Add(new ColorCase("shared_vertex_corner_mapping", 1,
        [
            new Vector4(1 / 15f, 3 / 31f, 7 / 255f, .137f),
            new Vector4(13 / 15f, 17 / 31f, 97 / 255f, .731f),
            new Vector4(-.25f, 1.5f, .12345679f, 1.375f),
            new Vector4(4.125f, -.5f, 29 / 31f, -.125f)
        ]));
        return cases.ToArray();
    }

    private static MaterialCase[] Materials()
    {
        return
        [
            new MaterialCase("opaque_textured", ModelAlphaMode.Opaque, true),
            new MaterialCase("opaque_untextured", ModelAlphaMode.Opaque, false),
            new MaterialCase("mask_textured", ModelAlphaMode.Mask, true),
            new MaterialCase("mask_untextured", ModelAlphaMode.Mask, false),
            new MaterialCase("blend_textured", ModelAlphaMode.Blend, true),
            new MaterialCase("blend_untextured", ModelAlphaMode.Blend, false)
        ];
    }

    private static ModelDocument CreateDocument(ModelSourceKind kind, ColorCase[] cases, MaterialCase[] materials)
    {
        var document = new ModelDocument { Name = "metadata_independent_color_precision", SourceKind = kind };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        foreach (var item in materials.Reverse())
        {
            var material = new RenderMaterial
            {
                Name = item.Name,
                BaseColor = Vector4.One,
                AlphaMode = item.Mode,
                AlphaCutoff = .5f,
                Unlit = true,
                DoubleSided = true
            };
            if (item.Textured)
            {
                material.TextureIndex = document.Textures.Count;
                using var image = new Image<Rgba32>(2, 2,
                    new Rgba32(255, 255, 255, item.Mode == ModelAlphaMode.Opaque ? (byte)255 : (byte)128));
                using var png = new MemoryStream();
                image.SaveAsPng(png);
                document.Textures.Add(new ModelTexture { Name = item.Name + "_tex", PngBytes = png.ToArray() });
            }

            document.Materials.Add(material);
        }

        var mesh = new ModelMesh { Name = "cards" };
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var x = index % 16 + .5f;
            var row = index / 16;
            var y = row + .5f;
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = materials.Length - 1 - item.MaterialIndex,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - .42f, y - .42f, 0), Vector3.UnitZ, item.Colors[0], Vector2.Zero),
                    new ModelVertex(new Vector3(x + .42f, y - .42f, 0), Vector3.UnitZ, item.Colors[1], Vector2.UnitX),
                    new ModelVertex(new Vector3(x + .42f, y + .42f, 0), Vector3.UnitZ, item.Colors[2], Vector2.One),
                    new ModelVertex(new Vector3(x - .42f, y + .42f, 0), Vector3.UnitZ, item.Colors[3], Vector2.UnitY)
                ],
                Indices = [.. CornerIndices]
            });
        }

        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "cards", MeshIndex = 0 });
        document.Scenes[0].RootNodeIndices.Add(0);
        document.TriangleCount = cases.Length * 2;
        return document;
    }

    private static async Task RunBlender(string blender, string importer, string package, string script,
        string report, string output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python",
                     script, "--", importer, package, report, output
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Blender did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var cancelled = false;
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            cancelled = true;
        }

        var log = await stdout + "\n" + await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "blender-render.log"),
            $"PID {process.Id}; exit {process.ExitCode}; cancelled {cancelled}\n{log}", CancellationToken.None);
        Assert.False(cancelled, "Blender render timed out or was cancelled.\n" + log);
        Assert.True(process.ExitCode == 0, log);
        Assert.True(File.Exists(report), "Blender did not write the pixel report.\n" + log);
    }

    private sealed record ColorCase(string Name, int MaterialIndex, Vector4[] Colors, bool CheckOpaquePixels = false);

    private sealed record MaterialCase(string Name, ModelAlphaMode Mode, bool Textured);
}