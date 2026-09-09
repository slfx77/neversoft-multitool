using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendJointLocalMaterialTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const string Inspection = """
                                      import bpy, json, os, struct, sys
                                      output = sys.argv[sys.argv.index('--') + 1]
                                      checks = 0
                                      colors = struct.unpack('<4f', struct.pack('<4f', .31, .53, .77, .4))
                                      for name in ('nearest', 'linear', 'ordinary'):
                                          bpy.ops.wm.open_mainfile(filepath=os.path.join(output, name + '.blend'))
                                          for reopened in (0, 1):
                                              if reopened:
                                                  path = os.path.join(output, name + '-reopened.blend')
                                                  bpy.ops.wm.save_as_mainfile(filepath=path)
                                                  bpy.ops.wm.open_mainfile(filepath=path)
                                              marked = name != 'ordinary'
                                              for material_name in ('single', 'double'):
                                                  material = bpy.data.materials[material_name]
                                                  assert material.use_backface_culling == (material_name == 'single')
                                                  assert material.get('neversoft_standard_unlit_material_projection') == 'portable_unlit'
                                                  assert ('neversoft_joint_local_material_projection' in material) == marked
                                                  textures = [node for node in material.node_tree.nodes if node.type == 'TEX_IMAGE']
                                                  assert len(textures) == 1
                                                  texture = textures[0]
                                                  assert texture.interpolation == ('Linear' if name == 'linear' else 'Closest')
                                                  image = texture.image
                                                  assert tuple(image.size) == (2, 2) and image.packed_file is not None
                                                  assert image.alpha_mode == 'CHANNEL_PACKED'
                                                  test = material.node_tree.nodes['STANDARD_UNLIT_ALPHA_TEST']
                                                  assert test.operation == 'LESS_THAN' and test.inputs[1].default_value == .5
                                                  assert material.node_tree.nodes['STANDARD_UNLIT_COVERAGE'].operation == 'SUBTRACT'
                                                  assert material.surface_render_method == 'DITHERED'
                                                  if material_name == 'single':
                                                      with open(os.path.join(output, f'{name}-{reopened}.png'), 'wb') as f:
                                                          f.write(bytes(image.packed_file.data))
                                              meshes = [obj for obj in bpy.context.scene.objects if obj.type == 'MESH']
                                              assert len(meshes) == 2
                                              for obj in meshes:
                                                  color = obj.data.color_attributes['Color']
                                                  assert color.data_type == 'FLOAT_COLOR'
                                                  for corner in color.data:
                                                      assert tuple(corner.color) == colors, (tuple(corner.color), colors)
                                              checks += 1
                                      with open(os.path.join(output, 'report.json'), 'w', encoding='utf-8') as f:
                                          json.dump({'checks': checks}, f, indent=2)
                                      """;

    private static readonly byte[] SourcePixels =
        [16, 32, 64, 255, 64, 128, 192, 128, 255, 0, 255, 0, 0, 0, 0, 255];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Package_AuthoredSamplerIsExplicitRegardlessOfBindMode(bool marked, bool nearest)
    {
        using var stream = new MemoryStream();
        BlendPackageWriter.Write(CreateDocument(marked, nearest), stream, "material.blend");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var texture = manifest.RootElement.GetProperty("Textures")[0];
        Assert.True(texture.TryGetProperty("NearestFilter", out var sampler));
        Assert.Equal(nearest, sampler.GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Package_NativeAndLitMaterialsStillRetainAuthoredSamplerData(bool native)
    {
        var document = CreateDocument(true, true);
        foreach (var material in document.Materials)
        {
            if (native)
            {
                material.NativeMetadata.Add(new TestNativeMetadata());
            }
            else
            {
                material.Unlit = false;
            }
        }

        using var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "material.blend");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        Assert.True(manifest.RootElement.GetProperty("Textures")[0].GetProperty("NearestFilter").GetBoolean());
    }

    [Fact]
    public async Task Export_CullingSamplerSourcePixelsAndColorsSurviveSaveReopen()
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender),
            "Set NEVERSOFT_BLENDER_HELPER to run the saved material regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "bind-material-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained material evidence: {output}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        foreach (var (name, marked, nearest) in new[]
                     { ("nearest", true, true), ("linear", true, false), ("ordinary", false, true) })
        {
            var result = new BlendModelExporter().Export(CreateDocument(marked, nearest), new MeshExportRequest
            {
                OutputDirectory = output,
                OutputStem = name,
                BlenderHelperPath = blender,
                CancellationToken = deadline.Token
            });
            Assert.Single(result.OutputPaths);
        }

        var script = Path.Combine(output, "inspect.py");
        await File.WriteAllTextAsync(script, Inspection, deadline.Token);
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python", script, "--", output
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Blender did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var cancelled = false;
        try
        {
            await process.WaitForExitAsync(deadline.Token);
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
        await File.WriteAllTextAsync(Path.Combine(output, "inspection.log"),
            $"PID {process.Id}; exit {process.ExitCode}; cancelled {cancelled}\n{log}", CancellationToken.None);
        Assert.False(cancelled, log);
        Assert.True(process.ExitCode == 0, log);
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "report.json"), TestContext.Current.CancellationToken));
        Assert.Equal(6, report.RootElement.GetProperty("checks").GetInt32());

        // Decode the actual packed PNG using a different library, not Blender's
        // interpreted float pixel buffer. Transparent RGB is source data too.
        foreach (var name in new[] { "nearest", "linear", "ordinary" })
        {
            foreach (var reopened in new[] { 0, 1 })
            {
                using var image = await Image.LoadAsync<Rgba32>(Path.Combine(output, $"{name}-{reopened}.png"), TestContext.Current.CancellationToken);
                Assert.Equal(2, image.Width);
                Assert.Equal(2, image.Height);
                var pixels = new byte[SourcePixels.Length];
                image.CopyPixelDataTo(pixels);
                for (var i = 0; i < pixels.Length; i++)
                {
                    Assert.InRange(Math.Abs(pixels[i] - SourcePixels[i]), 0, 1);
                }
            }
        }
    }

    private static ModelDocument CreateDocument(bool marked, bool nearest)
    {
        var document = new ModelDocument { Name = "material", SourceKind = ModelSourceKind.Generic };
        var skeleton = new ModelSkeleton
        {
            Name = "rig",
            BindMode = marked ? ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind : ModelSkeletonBindMode.Standard
        };
        skeleton.Bones.Add(new ModelBone { Name = "joint" });
        document.Skeletons.Add(skeleton);
        document.Textures.Add(new ModelTexture
        {
            Name = "source_rgba",
            PngBytes = ImageWriter.WritePngToMemory(2, 2, SourcePixels),
            NearestFilter = nearest
        });
        var mesh = new ModelMesh { Name = "mesh" };
        for (var i = 0; i < 2; i++)
        {
            document.Materials.Add(new RenderMaterial
            {
                Name = i == 0 ? "single" : "double",
                TextureIndex = 0,
                DoubleSided = i != 0,
                AlphaMode = ModelAlphaMode.Mask,
                AlphaCutoff = .5f
            });
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = $"triangle_{i}",
                MaterialIndex = i,
                Vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
                    .Select(position => new ModelVertex(position, Vector3.UnitZ,
                        new Vector4(.31f, .53f, .77f, .4f), new Vector2(.25f))).ToArray(),
                Indices = [0, 1, 2],
                Skin = new ModelSkinBinding
                {
                    SkeletonIndex = 0,
                    Influences =
                        [ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)]
                }
            });
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, "node", mesh);
        return document;
    }

    private sealed record TestNativeMetadata() : NativeRenderMetadata("synthetic_native_control");
}