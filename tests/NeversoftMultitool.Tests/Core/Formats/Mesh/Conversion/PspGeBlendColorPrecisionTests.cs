using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Preserve the portable PSP vertex multipliers, not native lighting or RGB
///     doubling. Exact saved attributes and independent scene-linear pixels guard
///     separate stages: shader wiring alone cannot expose BYTE_COLOR quantization.
/// </summary>
public sealed class PspGeBlendColorPrecisionTests(TestPaths paths, ITestOutputHelper testOutput)
{
    // Eevee's emission accumulation uses half-float precision even when the
    // retained EXR is float32. One half-float step below 1 is 1/2048. Blending
    // adds a second rounded contribution; allow two steps on that path only.
    // Both bounds are below the old BYTE_COLOR error for the 13/15 witness.
    private const float OpaquePixelTolerance = 1f / 2048f;
    private const float BlendPixelTolerance = 1f / 1024f;

    private const string RenderScript = """
                                        import bpy
                                        import importlib.util
                                        import io
                                        import json
                                        import os
                                        import sys
                                        import numpy as np
                                        from mathutils import Vector
                                        from bpy_extras.object_utils import world_to_camera_view

                                        importer, package_path, report_path, output = sys.argv[sys.argv.index('--') + 1:]
                                        spec = importlib.util.spec_from_file_location('actual_packaged_importer', importer)
                                        helper = importlib.util.module_from_spec(spec)
                                        spec.loader.exec_module(helper)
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
                                            image_node = material.node_tree.nodes.get('PSP_TEXTURE')
                                            image = image_node.image if image_node is not None else None
                                            rows[material.name] = {
                                                'colorStorage': layer.data_type,
                                                'loopColors': [list(corner.color) for corner in layer.data],
                                                'hasPspShader': material.node_tree.nodes.get('PSP_EMISSION') is not None,
                                                'projection': material.get('neversoft_psp_alpha_projection'),
                                                'metadata': json.loads(material.get('neversoft_native_metadata', '[]')),
                                                'imageAlphaMode': image.alpha_mode if image else None,
                                                'imageAlpha': image.pixels[3] if image else None
                                            }
                                            if image is not None:
                                                assert image.packed_file is not None
                                                with open(os.path.join(output, material.name + '-packed.png'), 'wb') as packed:
                                                    packed.write(bytes(image.packed_file.data))
                                            centers[material.name] = obj.matrix_world @ (
                                                sum((v.co for v in obj.data.vertices), Vector()) / len(obj.data.vertices))

                                        # The exported meshes, colors, shader graphs and images are unchanged.
                                        # Only presentation context is fixed for a scene-linear emission oracle.
                                        for obj in list(scene.objects):
                                            if obj.type in ('CAMERA', 'LIGHT'):
                                                bpy.data.objects.remove(obj, do_unlink=True)
                                        camera_data = bpy.data.cameras.new('PspColorCamera')
                                        camera = bpy.data.objects.new('PspColorCamera', camera_data)
                                        scene.collection.objects.link(camera)
                                        row_count = (len(meshes) + 5) // 6
                                        center_z = row_count / 2.0
                                        camera.location = (3.0, -10.0, center_z)
                                        camera.rotation_euler = (Vector((3.0, 0.0, center_z)) - camera.location).to_track_quat('-Z', 'Y').to_euler()
                                        camera_data.type = 'ORTHO'
                                        camera_data.ortho_scale = 6.4
                                        scene.camera = camera
                                        scene.render.engine = 'BLENDER_EEVEE'
                                        scene.render.resolution_x = 384
                                        scene.render.resolution_y = row_count * 64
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
                                        world = bpy.data.worlds.new('PspColorWorld')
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
                                            for material, center in centers.items():
                                                uv = world_to_camera_view(scene, camera, center)
                                                x, y = round(uv.x * width - .5), round(uv.y * height - .5)
                                                assert 4 <= x < width - 4 and 4 <= y < height - 4, (material, x, y)
                                                rows[material][name] = pixels[y-3:y+4, x-3:x+4].mean(axis=(0, 1)).tolist()
                                            bpy.data.images.remove(image)
                                        with open(report_path, 'w', encoding='utf-8') as report:
                                            json.dump({'version': bpy.app.version_string, 'engine': scene.render.engine,
                                                       'reopened': True, 'materials': rows}, report, indent=2)
                                        """;

    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.XbxScene)]
    public async Task Blender_PspMaterialColorsRemainExactAfterSaveReopenAndInPortablePixels(ModelSourceKind kind)
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender) || !File.Exists(importer),
            "Set NEVERSOFT_BLENDER_HELPER and provide the packaged importer for the Blender precision regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "psp-color-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained PSP color evidence ({kind}): {output}");
        var cases = Cases();
        var package = Path.Combine(output, "fixture.zip");
        await using (var stream = File.Create(package))
        {
            BlendPackageWriter.Write(CreateDocument(kind, cases), stream, Path.Combine(output, "fixture.blend"));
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
        Assert.Equal("BLENDER_EEVEE", result.GetProperty("engine").GetString());
        var rows = result.GetProperty("materials");
        Assert.Equal(cases.Length, rows.EnumerateObject().Count());
        var maxPixelError = 0f;
        foreach (var item in cases)
        {
            var row = rows.GetProperty(item.Name);
            Assert.Equal("FLOAT_COLOR", row.GetProperty("colorStorage").GetString());
            var colors = row.GetProperty("loopColors").EnumerateArray().ToArray();
            Assert.Equal(6, colors.Length);
            foreach (var color in colors)
            {
                Assert.Equal(new[] { item.Color.X, item.Color.Y, item.Color.Z, item.Color.W },
                    color.EnumerateArray().Select(value => value.GetSingle()).ToArray());
            }

            Assert.Equal(item.Psp, row.GetProperty("hasPspShader").GetBoolean());
            if (!item.Psp)
            {
                continue;
            }

            Assert.Equal("material_texture_vertex_product", row.GetProperty("projection").GetString());
            var native = Assert.Single(row.GetProperty("metadata").EnumerateArray());
            Assert.Equal("psp_ge_material", native.GetProperty("kind").GetString());
            Assert.Equal(item.TextureFunction, native.GetProperty("textureFunction").GetUInt32());
            Assert.Equal(item.Lighting, native.GetProperty("lightingEnable").GetUInt32());
            Assert.Equal(item.Lighting != 0, native.GetProperty("lightingUnapplied").GetBoolean());
            Assert.Equal(item.Texture.HasValue && (item.TextureFunction & 0x10000) != 0,
                native.GetProperty("rgbDoublingUnapplied").GetBoolean());
            // Inspect the material's saved/reopened JSON, not just the ZIP.
            // Missing registers stay null; even a NaN exponent payload is raw
            // data, not a Python/JSON floating-point value or a shader input.
            Assert.Equal(item.MaterialSpecularColor,
                NullableUInt(native.GetProperty("materialSpecularColor")));
            Assert.Equal(item.MaterialSpecularExponentRaw,
                NullableUInt(native.GetProperty("materialSpecularExponentRaw")));

            if (item.Texture is { } sourcePixel)
            {
                Assert.Equal("CHANNEL_PACKED", row.GetProperty("imageAlphaMode").GetString());
                using var image = await Image.LoadAsync<Rgba32>(Path.Combine(output, item.Name + "-packed.png"), TestContext.Current.CancellationToken);
                Assert.Equal(2, image.Width);
                Assert.Equal(2, image.Height);
                for (var y = 0; y < image.Height; y++)
                {
                    for (var x = 0; x < image.Width; x++)
                    {
                        Assert.Equal(sourcePixel, image[x, y]);
                    }
                }

                Assert.InRange(Math.Abs(row.GetProperty("imageAlpha").GetSingle() - sourcePixel.A / 255f),
                    0f, 1e-7f);
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, row.GetProperty("imageAlpha").ValueKind);
            }

            var rgb = new Vector3(item.Color.X * item.BaseColor.X, item.Color.Y * item.BaseColor.Y,
                item.Color.Z * item.BaseColor.Z);
            if (item.Texture is { } pixel)
            {
                rgb *= new Vector3(SrgbToLinear(pixel.R), SrgbToLinear(pixel.G), SrgbToLinear(pixel.B));
            }

            var alpha = item.Color.W * item.BaseColor.W * (item.Texture?.A / 255f ?? 1f);
            var coverage = item.Mode switch
            {
                ModelAlphaMode.Opaque => 1f,
                ModelAlphaMode.Mask => alpha >= .5f ? 1f : 0f,
                _ => alpha
            };
            foreach (var (name, background) in new[] { ("black", 0f), ("gray", .25f) })
            {
                var expected = rgb * coverage + new Vector3(background * (1f - coverage));
                var actual = row.GetProperty(name);
                var error = Vector3.Abs(new Vector3(actual[0].GetSingle(), actual[1].GetSingle(),
                    actual[2].GetSingle()) - expected);
                var maximum = Math.Max(error.X, Math.Max(error.Y, error.Z));
                maxPixelError = Math.Max(maxPixelError, maximum);
                var tolerance = item.Mode == ModelAlphaMode.Blend ? BlendPixelTolerance : OpaquePixelTolerance;
                Assert.True(maximum <= tolerance,
                    $"{item.Name} on {name}: scene-linear error {maximum:R} exceeds {tolerance:R}; expected {expected}.");
                Assert.InRange(actual[3].GetSingle(), .99999f, 1.00001f);
            }
        }

        testOutput.WriteLine($"Maximum independent scene-linear pixel error: {maxPixelError:R}");
    }

    private static float SrgbToLinear(byte value)
    {
        var encoded = value / 255f;
        return encoded <= .04045f ? encoded / 12.92f : MathF.Pow((encoded + .055f) / 1.055f, 2.4f);
    }

    private static uint? NullableUInt(JsonElement value)
    {
        return value.ValueKind == JsonValueKind.Null ? null : value.GetUInt32();
    }

    private static ColorCase[] Cases()
    {
        // Every RGBA channel visits all sixteen authored n/15 values. Alternating
        // zero/fractional texture alpha must not darken opaque source RGB. Lit
        // double-tagged controls remain the SAME explicitly portable shader.
        // The sixteen cards also cover the cross product of absent/zero/two
        // nonzero colors and absent/zero/finite/NaN raw exponent registers.
        uint?[] specularColors = [null, 0u, 0x6E4F42u, 0xFFFFFFu];
        uint?[] specularExponents = [null, 0u, 0x418000u, 0x7FC012u];
        var cases = Enumerable.Range(0, 16).Select(index => new ColorCase(
            $"rgba4444_{index:00}",
            new Vector4(index / 15f, (index + 5) % 16 / 15f, (index + 11) % 16 / 15f,
                (index + 7) % 16 / 15f), Vector4.One,
            Texture: new Rgba32(255, 255, 255, (byte)(index % 2 * 128)),
            TextureFunction: index % 2 == 0 ? 0x100u : 0x10100u, Lighting: (uint)(index % 2),
            MaterialSpecularColor: specularColors[index % 4],
            MaterialSpecularExponentRaw: specularExponents[index / 4])).ToList();
        var color = new Vector4(13 / 15f, 9 / 15f, 6 / 15f, 7 / 15f);
        cases.AddRange([
            new ColorCase("rgb_untextured", color, Vector4.One),
            new ColorCase("rgb_texture", color, new Vector4(.75f, .5f, 1f, .5f),
                Texture: new Rgba32(128, 160, 96, 0)),
            new ColorCase("blend_all_factors", color, new Vector4(.75f, .5f, 1f, .5f),
                ModelAlphaMode.Blend, new Rgba32(255, 255, 255, 128)),
            new ColorCase("blend_zero_texture", color, Vector4.One, ModelAlphaMode.Blend,
                new Rgba32(128, 160, 96, 0)),
            new ColorCase("opaque_zero_factors", new Vector4(13 / 15f, 9 / 15f, 6 / 15f, 0),
                new Vector4(1f, 1f, 1f, 0), Texture: new Rgba32(255, 255, 255, 0)),
            new ColorCase("mask_equal", new Vector4(13 / 15f, 9 / 15f, 6 / 15f, 1),
                new Vector4(1f, 1f, 1f, .5f), ModelAlphaMode.Mask, new Rgba32(255, 255, 255, 255)),
            new ColorCase("mask_below", new Vector4(13 / 15f, 9 / 15f, 6 / 15f, 1),
                new Vector4(1f, 1f, 1f, .25f), ModelAlphaMode.Mask, new Rgba32(255, 255, 255, 255)),
            // A PSP-looking name and a neighboring PSP material do not enable
            // GE shading. All portable colors now retain their float precision.
            new ColorCase("psp_unmarked_normalized", color, Vector4.One, Psp: false),
            new ColorCase("ordinary_overbright", new Vector4(1.2f, .4f, .6f, .4f), Vector4.One, Psp: false)
        ]);
        return cases.ToArray();
    }

    private static ModelDocument CreateDocument(ModelSourceKind kind, ColorCase[] cases)
    {
        var document = new ModelDocument { Name = "psp_color_precision", SourceKind = kind };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        var mesh = new ModelMesh { Name = "mixed_material_primitives" };
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var material = new RenderMaterial
            {
                Name = item.Name,
                BaseColor = item.BaseColor,
                AlphaMode = item.Mode,
                AlphaCutoff = .5f,
                Unlit = true,
                DoubleSided = true
            };
            if (item.Texture is { } pixel)
            {
                material.TextureIndex = document.Textures.Count;
                using var image = new Image<Rgba32>(2, 2, pixel);
                using var png = new MemoryStream();
                image.SaveAsPng(png);
                document.Textures.Add(new ModelTexture { Name = item.Name + "_tex", PngBytes = png.ToArray() });
            }

            if (item.Psp)
            {
                material.NativeMetadata.Add(new PspGeMaterialRenderMetadata((uint)(0x5000 + index), null,
                    new PspGeMaterialInfo(0, item.Texture.HasValue ? 1u : 0u,
                        item.Mode == ModelAlphaMode.Blend ? 1u : 0u, 0,
                        item.TextureFunction, 0x101, 0, 0xFF0007, 0x32, null, null,
                        0, CullMode: 0, TextureMode: 0, LightingEnable: item.Lighting,
                        MaterialSpecularColor: item.MaterialSpecularColor,
                        MaterialSpecularExponentRaw: item.MaterialSpecularExponentRaw))
                {
                    BaseTextureDecoded = item.Texture.HasValue,
                    BaseTextureBound = item.Texture.HasValue
                });
            }
            // Reverse material order while keeping primitive order fixed. The
            // importer must use MaterialIndex, never the enclosing mesh/kind.
            document.Materials.Insert(0, material);
            var x = index % 6 + .5f;
            var row = index / 6;
            var y = row + .5f;
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = cases.Length - 1 - index,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - .42f, y - .42f, 0), Vector3.UnitZ, item.Color, Vector2.Zero),
                    new ModelVertex(new Vector3(x + .42f, y - .42f, 0), Vector3.UnitZ, item.Color, Vector2.UnitX),
                    new ModelVertex(new Vector3(x + .42f, y + .42f, 0), Vector3.UnitZ, item.Color, Vector2.One),
                    new ModelVertex(new Vector3(x - .42f, y + .42f, 0), Vector3.UnitZ, item.Color, Vector2.UnitY)
                ],
                Indices = [0, 1, 2, 0, 2, 3]
            });
        }

        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = mesh.Name, MeshIndex = 0 });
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

    private sealed record ColorCase(
        string Name,
        Vector4 Color,
        Vector4 BaseColor,
        ModelAlphaMode Mode = ModelAlphaMode.Opaque,
        Rgba32? Texture = null,
        bool Psp = true,
        uint TextureFunction = 0x100,
        uint Lighting = 0,
        uint? MaterialSpecularColor = null,
        uint? MaterialSpecularExponentRaw = null);
}