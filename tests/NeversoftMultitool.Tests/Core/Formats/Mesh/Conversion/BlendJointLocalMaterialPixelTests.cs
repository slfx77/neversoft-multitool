using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Independent scene-linear Eevee pixel oracle for the explicitly marked
///     portable unlit route. This does not establish native NDS lighting fidelity.
/// </summary>
public sealed class BlendJointLocalMaterialPixelTests(TestPaths paths, ITestOutputHelper testOutput)
{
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

                                        blend = os.path.join(output, 'fixture.blend')
                                        bpy.ops.wm.open_mainfile(filepath=blend)
                                        scene = bpy.context.scene
                                        scene.frame_set(0)
                                        bpy.context.view_layer.update()
                                        meshes = [obj for obj in scene.objects if obj.type == 'MESH']
                                        armature = next(obj for obj in scene.objects if obj.type == 'ARMATURE')
                                        joint_scale = list(armature.pose.bones[0].scale)
                                        rows, centers = {}, {}
                                        depsgraph = bpy.context.evaluated_depsgraph_get()
                                        for obj in meshes:
                                            material = obj.data.materials[0]
                                            layer = obj.data.color_attributes.get('Color')
                                            rows[material.name] = {
                                                'projection': material.get('neversoft_joint_local_material_projection'),
                                                'colorStorage': layer.data_type,
                                                'vertexColor': list(layer.data[0].color),
                                                'hasArmatureModifier': any(mod.type == 'ARMATURE' and mod.object == armature for mod in obj.modifiers)
                                            }
                                            evaluated = obj.evaluated_get(depsgraph)
                                            centers[material.name] = evaluated.matrix_world @ (
                                                sum((v.co for v in evaluated.data.vertices), Vector()) / len(evaluated.data.vertices))

                                        # Keep the actual exported armature and singular pose intact. Only the
                                        # camera, lights and world are replaced to make the pixel oracle fixed.
                                        for obj in list(scene.objects):
                                            if obj.type in ('CAMERA', 'LIGHT'):
                                                bpy.data.objects.remove(obj, do_unlink=True)
                                        camera_data = bpy.data.cameras.new('JointLocalPixelCamera')
                                        camera = bpy.data.objects.new('JointLocalPixelCamera', camera_data)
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
                                        world = bpy.data.worlds.new('JointLocalPixelWorld')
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
                                                       'reopened': True, 'jointScale': joint_scale, 'materials': rows}, report, indent=2)
                                        """;

    [Fact]
    public async Task Blender_MarkedUnlitMaterialsRenderPortableRgbAndAlphaAfterReopen()
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender) || !File.Exists(importer),
            "Set NEVERSOFT_BLENDER_HELPER and provide the packaged importer for the real Eevee pixel regression.");
        var output = Path.Combine(FindOutputRoot(), "bind-pixel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained joint-local pixel evidence: {output}");
        var cases = Cases();
        var package = Path.Combine(output, "fixture.zip");
        await using (var stream = File.Create(package))
        {
            BlendPackageWriter.Write(CreateDocument(cases), stream, Path.Combine(output, "fixture.blend"));
        }

        var script = Path.Combine(output, "render.py");
        var report = Path.Combine(output, "pixels.json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        await File.WriteAllTextAsync(script, RenderScript, timeout.Token);
        await RunBlender(blender, importer, package, script, report, output, timeout.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, timeout.Token));
        var result = json.RootElement;
        Assert.Equal("BLENDER_EEVEE", result.GetProperty("engine").GetString());
        Assert.True(result.GetProperty("reopened").GetBoolean());
        Assert.Equal(0f, result.GetProperty("jointScale")[2].GetSingle());
        var rows = result.GetProperty("materials");
        Assert.Equal(cases.Length, rows.EnumerateObject().Count());
        foreach (var item in cases)
        {
            var row = rows.GetProperty(item.Name);
            Assert.Equal("portable_unlit", row.GetProperty("projection").GetString());
            Assert.Equal("FLOAT_COLOR", row.GetProperty("colorStorage").GetString());
            Assert.True(row.GetProperty("hasArmatureModifier").GetBoolean());
            Assert.Equal(item.VertexRgb.X, row.GetProperty("vertexColor")[0].GetSingle());
            Assert.Equal(item.VertexRgb.Y, row.GetProperty("vertexColor")[1].GetSingle());
            Assert.Equal(item.VertexRgb.Z, row.GetProperty("vertexColor")[2].GetSingle());
            Assert.Equal(item.VertexAlpha, row.GetProperty("vertexColor")[3].GetSingle());
            if (item.ColoredTexture)
            {
                continue; // independent identical-texture control below
            }

            var rgb = item.VertexRgb * item.BaseRgb;
            var alpha = item.VertexAlpha * item.BaseAlpha * (item.TextureAlpha / 255f ?? 1f);
            var coverage = item.Mode switch
            {
                ModelAlphaMode.Opaque => 1f,
                ModelAlphaMode.Mask => alpha >= item.Cutoff ? 1f : 0f,
                _ => alpha
            };
            foreach (var (name, background) in new[] { ("black", 0f), ("gray", .25f) })
            {
                AssertPixel(row.GetProperty(name), rgb * coverage + new Vector3(background * (1f - coverage)),
                    item.Name + " on " + name);
            }
        }

        // Use an identical colored texture as the independent control: this
        // checks RGB multiplication without assuming a texture color-space
        // conversion or using material-node output as the expected value.
        var control = Vector(rows.GetProperty("texture_rgb_control").GetProperty("black"));
        var modulation = cases.Single(item => item.Name == "texture_rgb_modulated");
        AssertPixel(rows.GetProperty(modulation.Name).GetProperty("black"),
            control * modulation.VertexRgb * modulation.BaseRgb, "colored texture RGB product");
        Assert.True(control.X > control.Y && control.Y > control.Z && control.Z > .005f,
            "The colored-texture control must remain nonwhite, nonblack and RGB-ordered.");
    }

    private static MaterialCase[] Cases()
    {
        return
        [
            new MaterialCase("opaque_zero_alpha", ModelAlphaMode.Opaque, 0, 0f, 0f),
            new MaterialCase("opaque_partial_alpha", ModelAlphaMode.Opaque, 128, .4f, .25f),
            // Equality is exactly representable: base alpha .5, texture/vertex 1.
            new MaterialCase("mask_equal", ModelAlphaMode.Mask, 255, 1f, .5f),
            new MaterialCase("mask_below", ModelAlphaMode.Mask, 255, 1f, .25f),
            new MaterialCase("blend_all_factors", ModelAlphaMode.Blend, 128, .4f, .5f),
            new MaterialCase("blend_untextured", ModelAlphaMode.Blend, null, .4f, .5f),
            new MaterialCase("blend_zero_alpha", ModelAlphaMode.Blend, 0, .4f, .5f),
            new MaterialCase("texture_rgb_control", ModelAlphaMode.Opaque, 255, 1f, 1f,
                ColoredTexture: true, VertexColor: Vector3.One, BaseColor: Vector3.One),
            new MaterialCase("texture_rgb_modulated", ModelAlphaMode.Opaque, 255, .4f, .5f, ColoredTexture: true)
        ];
    }

    private static ModelDocument CreateDocument(MaterialCase[] cases)
    {
        var document = new ModelDocument { Name = "joint_local_pixels", SourceKind = ModelSourceKind.Generic };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        var skeleton = new ModelSkeleton
        {
            Name = "flat_identity_rest",
            BindMode = ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind
        };
        skeleton.Bones.Add(new ModelBone
        {
            Name = "singular_planar_joint",
            LocalTransform = Matrix4x4.CreateScale(1f, 1f, 0f),
            InverseBindMatrix = Matrix4x4.Identity
        });
        document.Skeletons.Add(skeleton);
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var material = new RenderMaterial
            {
                Name = item.Name,
                Unlit = true,
                AlphaMode = item.Mode,
                AlphaCutoff = item.Cutoff,
                BaseColor = new Vector4(item.BaseRgb, item.BaseAlpha),
                DoubleSided = true
            };
            if (item.TextureAlpha is { } alpha)
            {
                material.TextureIndex = document.Textures.Count;
                using var image = new Image<Rgba32>(2, 2, item.ColoredTexture
                    ? new Rgba32(160, 96, 32, alpha)
                    : new Rgba32(255, 255, 255, alpha));
                using var png = new MemoryStream();
                image.SaveAsPng(png);
                document.Textures.Add(new ModelTexture { Name = item.Name + "_tex", PngBytes = png.ToArray() });
            }

            document.Materials.Add(material);
            var x = index % 6 + .5f;
            var row = index / 6;
            var y = row + .5f;
            var color = new Vector4(item.VertexRgb, item.VertexAlpha);
            var mesh = new ModelMesh { Name = item.Name };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = index,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - .42f, y - .42f, 0), Vector3.UnitZ, color, Vector2.Zero),
                    new ModelVertex(new Vector3(x + .42f, y - .42f, 0), Vector3.UnitZ, color, Vector2.UnitX),
                    new ModelVertex(new Vector3(x + .42f, y + .42f, 0), Vector3.UnitZ, color, Vector2.One),
                    new ModelVertex(new Vector3(x - .42f, y + .42f, 0), Vector3.UnitZ, color, Vector2.UnitY)
                ],
                Indices = [0, 1, 2, 0, 2, 3],
                Skin = new ModelSkinBinding
                {
                    SkeletonIndex = 0,
                    Influences =
                    [
                        ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0),
                        ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)
                    ]
                }
            });
            document.Nodes.Add(new ModelNode { Name = item.Name, MeshIndex = document.Meshes.Count });
            document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count - 1);
            document.Meshes.Add(mesh);
            document.TriangleCount += 2;
        }

        return document;
    }

    private static Vector3 Vector(JsonElement value)
    {
        return new Vector3(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
    }

    private static void AssertPixel(JsonElement actual, Vector3 expected, string label)
    {
        var error = Vector3.Abs(Vector(actual) - expected);
        Assert.True(Math.Max(error.X, Math.Max(error.Y, error.Z)) < .02f,
            $"{label}: expected scene-linear RGB {expected}, rendered {Vector(actual)} (tolerance .02).");
        Assert.InRange(actual[3].GetSingle(), .999f, 1.001f);
    }

    private string FindOutputRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        return paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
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
            $"Blender PID {process.Id}; exit {process.ExitCode}; cancelled {cancelled}\n{log}", CancellationToken.None);
        Assert.False(cancelled, "Blender render timed out or was cancelled.\n" + log);
        Assert.True(process.ExitCode == 0, log);
        Assert.True(File.Exists(report), "Blender did not write the pixel report.\n" + log);
    }

    private sealed record MaterialCase(
        string Name,
        ModelAlphaMode Mode,
        byte? TextureAlpha,
        float VertexAlpha,
        float BaseAlpha,
        float Cutoff = .5f,
        bool ColoredTexture = false,
        Vector3? VertexColor = null,
        Vector3? BaseColor = null)
    {
        public Vector3 VertexRgb => VertexColor ?? new Vector3(.31f, .53f, .77f);
        public Vector3 BaseRgb => BaseColor ?? new Vector3(.5f, .25f, 1f);
    }
}