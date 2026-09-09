using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspGeBlendCullingTests(TestPaths paths)
{
    private const string InspectScript = """
                                         import bpy
                                         import json
                                         import sys
                                         args = sys.argv[sys.argv.index("--") + 1:]
                                         bpy.ops.wm.open_mainfile(filepath=args[0])
                                         report = {}
                                         for obj in bpy.context.scene.objects:
                                             if obj.type != "MESH":
                                                 continue
                                             polygon = obj.data.polygons[0]
                                             material = obj.data.materials[polygon.material_index]
                                             normal = obj.matrix_world.to_3x3().inverted().transposed() @ polygon.normal
                                             normal.normalize()
                                             report[material.name] = {"cull": material.use_backface_culling, "normalY": normal.y}
                                         with open(args[1], "w", encoding="utf-8") as output:
                                             json.dump(report, output, indent=2)
                                         """;

    [Fact]
    public async Task Blend_RetainsProjectedPspCullingAndWindingWithoutChangingOtherFamilies()
    {
        var helper = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(helper) || !File.Exists(helper),
            "Set NEVERSOFT_BLENDER_HELPER to run the headless Blender culling round trip.");
        var output = Path.Combine(FindOutputRoot(),
            "psp-ge-blend-culling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);

        var document = new ModelDocument { Name = "psp-culling", SourceKind = ModelSourceKind.XbxScene };
        AddTriangle(document, "psp_ccw", new PspGeMaterialRenderMetadata(1, null, State(1, 0)), false, false);
        AddTriangle(document, "psp_cw", new PspGeMaterialRenderMetadata(2, null, State(1, 1)), false, true);
        AddTriangle(document, "psp_disabled", new PspGeMaterialRenderMetadata(3, null, State(0, 1)), true, false);
        AddTriangle(document, "psp_unknown", new PspGeMaterialRenderMetadata(4, null, State(1, null)), true, false);
        // The new PSP-specific importer gate must not alter an unrelated
        // family's historical Blender material behavior.
        AddTriangle(document, "non_psp", null, false, false);

        var result = ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = output,
            Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helper
        });
        var blend = Assert.Single(result.OutputPaths);
        var script = Path.Combine(output, "inspect_culling.py");
        var report = Path.Combine(output, "culling.json");
        await File.WriteAllTextAsync(script, InspectScript, TestContext.Current.CancellationToken);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
            {
                FileName = helper,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        foreach (var arg in new[]
                 {
                     "-b", "--factory-startup", "--python-exit-code", "1", "--python",
                     script, "--", blend, report
                 })
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }

        Assert.True(process.ExitCode == 0, await stdout + await stderr);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken));
        var rows = json.RootElement;
        Assert.Equal(5, rows.EnumerateObject().Count());
        foreach (var name in new[] { "psp_ccw", "psp_cw", "psp_disabled", "psp_unknown", "non_psp" })
        {
            var row = rows.GetProperty(name);
            Assert.Equal(name is "psp_ccw" or "psp_cw", row.GetProperty("cull").GetBoolean());
            // IR XY maps to Blender XZ by a proper rotation: the CCW
            // triangle's normal is -Y, and the already-reversed one is +Y.
            var normalY = row.GetProperty("normalY").GetSingle();
            Assert.InRange(normalY, name == "psp_cw" ? 0.999f : -1.001f,
                name == "psp_cw" ? 1.001f : -0.999f);
        }
    }

    private static PspGeMaterialInfo State(uint enable, uint? mode)
    {
        return new PspGeMaterialInfo(
            enable, 0, 0, 0, null, null, null, null, null, null, null, CullMode: mode);
    }

    private string FindOutputRoot()
    {
        // Some older tests create a nearer bin/.../TestOutput. Prefer the
        // workspace's retained evidence directory when running from source.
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

    private static void AddTriangle(ModelDocument document, string name,
        PspGeMaterialRenderMetadata? metadata, bool doubleSided, bool reverse)
    {
        var material = new RenderMaterial { Name = name, DoubleSided = doubleSided };
        if (metadata != null)
        {
            material.NativeMetadata.Add(metadata);
        }

        var index = document.Materials.Count;
        document.Materials.Add(material);
        var mesh = new ModelMesh { Name = name };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = name,
            MaterialIndex = index,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.Zero)
            ],
            Indices = reverse ? [0, 2, 1] : [0, 1, 2]
        });
        document.Nodes.Add(new ModelNode { Name = name, MeshIndex = document.Meshes.Count });
        if (document.Scenes.Count == 0)
        {
            document.Scenes.Add(new ModelScene { Name = document.Name });
        }

        document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count - 1);
        document.Meshes.Add(mesh);
        document.TriangleCount++;
    }
}