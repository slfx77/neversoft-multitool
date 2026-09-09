using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Independent saved-Blender oracle for the standard unlit IR projection.
///     Native/lit recipes are excluded; this is not native console shading parity.
/// </summary>
public sealed class BlendStandardUnlitMaterialTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const float OpaqueTolerance = 1f / 2048f;
    private const float BlendTolerance = 1f / 1024f;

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

                                        def image_nodes(tree):
                                            for node in tree.nodes:
                                                if node.type == 'TEX_IMAGE' and node.image is not None:
                                                    yield node
                                                elif node.type == 'GROUP' and node.node_tree is not None:
                                                    yield from image_nodes(node.node_tree)

                                        meshes = [obj for obj in scene.objects if obj.type == 'MESH']
                                        rows, centers = {}, {}
                                        for obj in meshes:
                                            material = obj.data.materials[0]
                                            layer = obj.data.color_attributes['Color']
                                            nodes = list(image_nodes(material.node_tree))
                                            images = {node.image.as_pointer(): node.image for node in nodes}
                                            assert len(images) <= 1, (material.name, list(images))
                                            image = next(iter(images.values()), None)
                                            rows[material.name] = {
                                                'projection': material.get('neversoft_standard_unlit_material_projection'),
                                                'jointLocalProjection': material.get('neversoft_joint_local_material_projection'),
                                                'metadata': json.loads(material.get('neversoft_native_metadata', '[]')),
                                                'hasStandardNodes': any(node.name.startswith('STANDARD_UNLIT_') for node in material.node_tree.nodes),
                                                'recipe': material.get('neversoft_viewport_blend_hint'),
                                                'backfaceCulling': material.use_backface_culling,
                                                'surfaceMethod': material.surface_render_method,
                                                'colorStorage': layer.data_type, 'colorDomain': layer.domain,
                                                'loopColors': [list(corner.color) for corner in layer.data],
                                                'imageName': image.name if image else None,
                                                'imageAlphaMode': image.alpha_mode if image else None,
                                                'samplers': [{'interpolation': node.interpolation, 'extension': node.extension} for node in nodes],
                                                'wrapU': material.get('neversoft_texture_wrap_u'),
                                                'wrapV': material.get('neversoft_texture_wrap_v')
                                            }
                                            if image is not None:
                                                assert image.packed_file is not None
                                                with open(os.path.join(output, material.name + '-packed.png'), 'wb') as packed:
                                                    packed.write(bytes(image.packed_file.data))
                                            centers[material.name] = obj.matrix_world @ (
                                                sum((vertex.co for vertex in obj.data.vertices), Vector()) / len(obj.data.vertices))

                                        # Actual exported geometry, material graphs, images and colors stay
                                        # unchanged. Only camera/world context is fixed for scene-linear pixels.
                                        for obj in list(scene.objects):
                                            if obj.type in ('CAMERA', 'LIGHT'):
                                                bpy.data.objects.remove(obj, do_unlink=True)
                                        row_count = (len(meshes) + 7) // 8
                                        camera_data = bpy.data.cameras.new('StandardUnlitCamera')
                                        camera = bpy.data.objects.new('StandardUnlitCamera', camera_data)
                                        scene.collection.objects.link(camera)
                                        center_z = row_count / 2.0
                                        camera.location = (4.0, -10.0, center_z)
                                        camera.rotation_euler = (Vector((4.0, 0.0, center_z)) - camera.location).to_track_quat('-Z', 'Y').to_euler()
                                        camera_data.type = 'ORTHO'
                                        camera_data.ortho_scale = max(8, row_count) + .4
                                        scene.camera = camera
                                        scene.render.engine = 'BLENDER_EEVEE'
                                        scene.render.resolution_x = 8 * 64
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
                                        world = bpy.data.worlds.new('StandardUnlitWorld')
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
    [InlineData(false)]
    [InlineData(true)]
    public void Package_AllSamplersSurviveIncludingNativeLitAndUnusedTextures(bool nearest)
    {
        var cases = new[]
        {
            new MaterialCase("standard", Pixels: TexturePixels.Colored, Nearest: nearest),
            new MaterialCase("native", Pixels: TexturePixels.Colored, Nearest: nearest, Native: true),
            new MaterialCase("lit", Pixels: TexturePixels.Colored, Nearest: nearest, Unlit: false)
        };
        var document = CreateDocument(ModelSourceKind.Generic, cases);
        document.Textures.Add(new ModelTexture { Name = "unused", NearestFilter = nearest });
        using var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "samplers.blend");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var textures = manifest.RootElement.GetProperty("Textures");
        Assert.Equal(4, textures.GetArrayLength());
        foreach (var texture in textures.EnumerateArray())
        {
            Assert.Equal(nearest, texture.GetProperty("NearestFilter").GetBoolean());
        }
    }

    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.XbxScene)]
    [InlineData(ModelSourceKind.Psx)]
    public async Task Blender_StandardUnlitRgbaSamplingAndExclusionsSurviveSaveReopen(ModelSourceKind kind)
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender) || !File.Exists(importer),
            "Set NEVERSOFT_BLENDER_HELPER and provide the packaged importer for the standard-unlit pixel regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "std-unlit-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained standard-unlit evidence ({kind}): {output}");
        var cases = Cases();
        var document = CreateDocument(kind, cases);
        var shared = document.Materials.Where(material => material.Name.StartsWith("shared_", StringComparison.Ordinal))
            .Select(material => material.TextureIndex).Distinct().ToArray();
        Assert.Single(shared); // positive and both negative controls share the exact IR resource
        var package = Path.Combine(output, "fixture.zip");
        await using (var stream = File.Create(package))
        {
            BlendPackageWriter.Write(document, stream, Path.Combine(output, "fixture.blend"));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(4));
        var script = Path.Combine(output, "render.py");
        var report = Path.Combine(output, "pixels.json");
        await File.WriteAllTextAsync(script, RenderScript, deadline.Token);
        await RunBlender(blender, importer, package, script, report, output, deadline.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, deadline.Token));
        var result = json.RootElement;
        Assert.True(result.GetProperty("reopened").GetBoolean());
        Assert.Equal("BLENDER_EEVEE", result.GetProperty("engine").GetString());
        var rows = result.GetProperty("materials");
        Assert.Equal(cases.Length, rows.EnumerateObject().Count());
        var maximumPixelError = 0f;
        var checkedPixels = 0;
        foreach (var item in cases)
        {
            var row = rows.GetProperty(item.Name);
            var standard = IsStandard(item, kind);
            Assert.Equal(standard ? "portable_unlit" : null, row.GetProperty("projection").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("jointLocalProjection").ValueKind);
            Assert.Equal(item.Native ? 1 : 0, row.GetProperty("metadata").GetArrayLength());
            Assert.Equal("FLOAT_COLOR", row.GetProperty("colorStorage").GetString());
            Assert.Equal("CORNER", row.GetProperty("colorDomain").GetString());
            var corners = row.GetProperty("loopColors").EnumerateArray().ToArray();
            Assert.Equal(6, corners.Length);
            foreach (var corner in corners)
            {
                Assert.Equal(new[] { item.Color.X, item.Color.Y, item.Color.Z, item.Color.W },
                    corner.EnumerateArray().Select(value => value.GetSingle()).ToArray());
            }

            if (!standard)
            {
                Assert.False(row.GetProperty("hasStandardNodes").GetBoolean());
                if (kind == ModelSourceKind.Psx && item.Name is "lookalike__st1" or "lookalike__st3")
                {
                    Assert.Equal("additive", row.GetProperty("recipe").GetString());
                }

                continue;
            }

            Assert.True(row.GetProperty("hasStandardNodes").GetBoolean());
            Assert.Equal(!item.DoubleSided, row.GetProperty("backfaceCulling").GetBoolean());
            Assert.Equal(item.Mode == ModelAlphaMode.Blend ? "BLENDED" : "DITHERED",
                row.GetProperty("surfaceMethod").GetString());
            if (item.Pixels != TexturePixels.None)
            {
                Assert.Equal("CHANNEL_PACKED", row.GetProperty("imageAlphaMode").GetString());
                Assert.Equal(item.WrapU.ToString(), row.GetProperty("wrapU").GetString());
                Assert.Equal(item.WrapV.ToString(), row.GetProperty("wrapV").GetString());
                var samplers = row.GetProperty("samplers").EnumerateArray().ToArray();
                var mixed = item.WrapU != item.WrapV;
                Assert.Equal(mixed && !item.Nearest ? 4 : 1, samplers.Length);
                foreach (var sampler in samplers)
                {
                    Assert.Equal(mixed || item.Nearest ? "Closest" : "Linear",
                        sampler.GetProperty("interpolation").GetString());
                }

                if (!mixed)
                {
                    Assert.Equal(item.WrapU switch
                    {
                        ModelTextureWrap.Repeat => "REPEAT",
                        ModelTextureWrap.ClampToEdge => "EXTEND",
                        ModelTextureWrap.MirroredRepeat => "MIRROR",
                        _ => throw new InvalidOperationException("Unexpected wrap mode.")
                    }, samplers[0].GetProperty("extension").GetString());
                }

                using var packed = await Image.LoadAsync<Rgba32>(Path.Combine(output, item.Name + "-packed.png"), TestContext.Current.CancellationToken);
                Assert.Equal(2, packed.Width);
                Assert.Equal(2, packed.Height);
                var original = CreatePixels(item.Pixels);
                for (var y = 0; y < 2; y++)
                {
                    for (var x = 0; x < 2; x++)
                    {
                        Assert.Equal(original[y * 2 + x], packed[x, y]);
                    }
                }
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, row.GetProperty("imageAlphaMode").ValueKind);
            }

            var sampled = Sample(item);
            var rgb = new Vector3(item.Color.X * item.BaseColor.X * sampled.X,
                item.Color.Y * item.BaseColor.Y * sampled.Y, item.Color.Z * item.BaseColor.Z * sampled.Z);
            var alpha = item.Color.W * item.BaseColor.W * sampled.W;
            var coverage = item.Mode switch
            {
                ModelAlphaMode.Opaque => 1f,
                ModelAlphaMode.Mask => alpha >= item.Cutoff ? 1f : 0f,
                _ => alpha
            };
            if (item is { BackFacing: true, DoubleSided: false })
            {
                coverage = 0;
            }

            foreach (var (name, background) in new[] { ("black", 0f), ("gray", .25f) })
            {
                var expected = rgb * coverage + new Vector3(background * (1f - coverage));
                var actual = row.GetProperty(name);
                var actualRgb = new Vector3(actual[0].GetSingle(), actual[1].GetSingle(), actual[2].GetSingle());
                var error = Vector3.Abs(actualRgb - expected);
                var maximum = Math.Max(error.X, Math.Max(error.Y, error.Z));
                maximumPixelError = Math.Max(maximumPixelError, maximum);
                var tolerance = item.Mode == ModelAlphaMode.Blend ? BlendTolerance : OpaqueTolerance;
                Assert.True(maximum <= tolerance,
                    $"{kind}/{item.Name} on {name}: expected {expected}, got {actualRgb}; " +
                    $"scene-linear error {maximum:R} exceeds {tolerance:R}.");
                Assert.InRange(actual[3].GetSingle(), .99999f, 1.00001f);
                checkedPixels++;
            }
        }

        var standardImage = rows.GetProperty("shared_standard").GetProperty("imageName").GetString();
        foreach (var name in new[] { "shared_native", "shared_lit" })
        {
            var control = rows.GetProperty(name);
            Assert.NotEqual(standardImage, control.GetProperty("imageName").GetString());
            Assert.NotEqual("CHANNEL_PACKED", control.GetProperty("imageAlphaMode").GetString());
        }

        testOutput.WriteLine($"{cases.Length} saved materials; {checkedPixels} independent RGB samples; " +
                             $"maximum scene-linear error {maximumPixelError:R}.");
    }

    private static bool IsStandard(MaterialCase item, ModelSourceKind kind)
    {
        return item is { Unlit: true, Native: false } &&
               !(kind == ModelSourceKind.Psx && item.Name is "lookalike__st1" or "lookalike__st3");
    }

    private static MaterialCase[] Cases()
    {
        var cases = new List<MaterialCase>
        {
            new("opaque_untextured"),
            new("opaque_colored_texture", Pixels: TexturePixels.Colored),
            new("opaque_zero_alpha_texture", Pixels: TexturePixels.ColoredZero),
            new("opaque_all_zero_alpha", Pixels: TexturePixels.ColoredZero, VertexAlpha: 0, BaseAlpha: 0),
            new("blend_untextured", ModelAlphaMode.Blend),
            new("blend_colored_texture", ModelAlphaMode.Blend, TexturePixels.ColoredHalf),
            new("blend_zero_texture", ModelAlphaMode.Blend, TexturePixels.ColoredZero),
            new("blend_zero_vertex", ModelAlphaMode.Blend, TexturePixels.Colored, VertexAlpha: 0),
            new("blend_zero_base", ModelAlphaMode.Blend, TexturePixels.Colored, BaseAlpha: 0),
            new("single_front", DoubleSided: false),
            new("single_back", DoubleSided: false, BackFacing: true),
            new("double_back", BackFacing: true),
            new("shared_standard", Pixels: TexturePixels.Pattern, Nearest: true, Shared: true),
            new("shared_native", Pixels: TexturePixels.Pattern, Nearest: true, Shared: true, Native: true),
            new("shared_lit", Pixels: TexturePixels.Pattern, Nearest: true, Shared: true, Unlit: false),
            new("lookalike__st1", Pixels: TexturePixels.Colored),
            new("lookalike__st3", Pixels: TexturePixels.Colored),
            new("lookalike__st1__conditional", Pixels: TexturePixels.Colored)
        };
        foreach (var textured in new[] { false, true })
        {
            foreach (var (name, alpha) in new[] { ("below", .25f), ("equal", .5f), ("above", .75f) })
            {
                cases.Add(new MaterialCase($"mask_{name}_{textured}", ModelAlphaMode.Mask,
                textured ? TexturePixels.Colored : TexturePixels.None, VertexAlpha: 1, BaseAlpha: alpha));
            }
        }

        foreach (var nearest in new[] { false, true })
        {
            foreach (var (u, v) in new[]
                 {
                     (ModelTextureWrap.Repeat, ModelTextureWrap.Repeat),
                     (ModelTextureWrap.ClampToEdge, ModelTextureWrap.ClampToEdge),
                     (ModelTextureWrap.MirroredRepeat, ModelTextureWrap.MirroredRepeat),
                     (ModelTextureWrap.Repeat, ModelTextureWrap.ClampToEdge),
                     (ModelTextureWrap.ClampToEdge, ModelTextureWrap.Repeat),
                     (ModelTextureWrap.MirroredRepeat, ModelTextureWrap.Repeat),
                     (ModelTextureWrap.Repeat, ModelTextureWrap.MirroredRepeat),
                     (ModelTextureWrap.MirroredRepeat, ModelTextureWrap.ClampToEdge),
                     (ModelTextureWrap.ClampToEdge, ModelTextureWrap.MirroredRepeat)
                 })
            {
                cases.Add(new MaterialCase($"sample_{nearest}_{u}_{v}", Pixels: TexturePixels.Pattern,
                    Nearest: nearest, WrapU: u, WrapV: v, Uv: new Vector2(-.1f, 1.2f)));
                if (!nearest)
                {
                    cases.Add(new MaterialCase($"seam_{u}_{v}", Pixels: TexturePixels.Pattern,
                    WrapU: u, WrapV: v, Uv: new Vector2(1f, 0f)));
                }
            }
        }

        return cases.ToArray();
    }

    private static Rgba32[] CreatePixels(TexturePixels kind)
    {
        return kind == TexturePixels.Pattern
            ?
            [
                new Rgba32(160, 96, 32, 255), new Rgba32(32, 192, 96, 255), new Rgba32(96, 32, 224, 255),
                new Rgba32(224, 160, 64, 255)
            ]
            : Enumerable.Repeat(new Rgba32(160, 96, 32, kind switch
            {
                TexturePixels.ColoredZero => 0,
                TexturePixels.ColoredHalf => 128,
                _ => 255
            }), 4).ToArray();
    }

    private static Vector4 Sample(MaterialCase item)
    {
        if (item.Pixels == TexturePixels.None)
        {
            return Vector4.One;
        }

        var pixels = CreatePixels(item.Pixels);

        Vector4 Tap(int x, int y)
        {
            var pixel = pixels[Address(y, item.WrapV) * 2 + Address(x, item.WrapU)];
            return new Vector4(Linear(pixel.R), Linear(pixel.G), Linear(pixel.B), pixel.A / 255f);
        }

        if (item.Nearest)
        {
            return Tap((int)MathF.Floor(item.SampleUv.X * 2), (int)MathF.Floor(item.SampleUv.Y * 2));
        }

        var x = item.SampleUv.X * 2 - .5f;
        var y = item.SampleUv.Y * 2 - .5f;
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        return Vector4.Lerp(Vector4.Lerp(Tap(ix, iy), Tap(ix + 1, iy), x - ix),
            Vector4.Lerp(Tap(ix, iy + 1), Tap(ix + 1, iy + 1), x - ix), y - iy);
    }

    private static int Address(int index, ModelTextureWrap wrap)
    {
        var mirrored = (index % 4 + 4) % 4;
        return wrap switch
        {
            ModelTextureWrap.ClampToEdge => Math.Clamp(index, 0, 1),
            ModelTextureWrap.Repeat => (index % 2 + 2) % 2,
            ModelTextureWrap.MirroredRepeat => mirrored < 2 ? mirrored : 3 - mirrored,
            _ => throw new InvalidOperationException("Unexpected sampler wrap.")
        };
    }

    private static float Linear(byte value)
    {
        var encoded = value / 255f;
        return encoded <= .04045f ? encoded / 12.92f : MathF.Pow((encoded + .055f) / 1.055f, 2.4f);
    }

    private static ModelDocument CreateDocument(ModelSourceKind kind, MaterialCase[] cases)
    {
        var document = new ModelDocument { Name = "standard_unlit", SourceKind = kind };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        var mesh = new ModelMesh { Name = "cards" };
        int? sharedTexture = null;
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var material = new RenderMaterial
            {
                Name = item.Name,
                BaseColor = item.BaseColor,
                Unlit = item.Unlit,
                AlphaMode = item.Mode,
                AlphaCutoff = item.Cutoff,
                DoubleSided = item.DoubleSided
            };
            if (item.Native)
            {
                material.NativeMetadata.Add(new TestNativeMetadata());
            }

            if (item.Pixels != TexturePixels.None)
            {
                if (item.Shared && sharedTexture is { } shared)
                {
                    material.TextureIndex = shared;
                }
                else
                {
                    material.TextureIndex = document.Textures.Count;
                    using var image = Image.LoadPixelData(CreatePixels(item.Pixels), 2, 2);
                    using var png = new MemoryStream();
                    image.SaveAsPng(png);
                    document.Textures.Add(new ModelTexture
                    {
                        Name = item.Name + "_tex",
                        PngBytes = png.ToArray(),
                        NearestFilter = item.Nearest,
                        WrapU = item.WrapU,
                        WrapV = item.WrapV
                    });
                    if (item.Shared)
                    {
                        sharedTexture = material.TextureIndex;
                    }
                }
            }

            document.Materials.Insert(0, material); // material order is independent of primitive order
            var x = index % 8 + .5f;
            var row = index / 8;
            var y = row + .5f;
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = cases.Length - 1 - index,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - .42f, y - .42f, 0), Vector3.UnitZ, item.Color, item.SampleUv),
                    new ModelVertex(new Vector3(x + .42f, y - .42f, 0), Vector3.UnitZ, item.Color, item.SampleUv),
                    new ModelVertex(new Vector3(x + .42f, y + .42f, 0), Vector3.UnitZ, item.Color, item.SampleUv),
                    new ModelVertex(new Vector3(x - .42f, y + .42f, 0), Vector3.UnitZ, item.Color, item.SampleUv)
                ],
                Indices = item.BackFacing ? [0, 2, 1, 0, 3, 2] : [0, 1, 2, 0, 2, 3]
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

    private enum TexturePixels
    {
        None,
        Colored,
        ColoredZero,
        ColoredHalf,
        Pattern
    }

    private sealed record TestNativeMetadata() : NativeRenderMetadata("synthetic_native_control");

    private sealed record MaterialCase(
        string Name,
        ModelAlphaMode Mode = ModelAlphaMode.Opaque,
        TexturePixels Pixels = TexturePixels.None,
        bool Nearest = false,
        ModelTextureWrap WrapU = ModelTextureWrap.Repeat,
        ModelTextureWrap WrapV = ModelTextureWrap.Repeat,
        Vector2? Uv = null,
        bool DoubleSided = true,
        bool BackFacing = false,
        float VertexAlpha = .37f,
        float BaseAlpha = .43f,
        float Cutoff = .5f,
        bool Native = false,
        bool Unlit = true,
        bool Shared = false)
    {
        public Vector4 Color => new(.31f, .53f, .77f, VertexAlpha);
        public Vector4 BaseColor => new(.75f, .5f, .9f, BaseAlpha);
        public Vector2 SampleUv => Uv ?? new Vector2(.25f);
    }
}