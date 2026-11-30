// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsSkaterExportCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task UsSk8landListsTheSameTwelveProsFromFileAndFolder()
    {
        var rom = Cartridge();
        var direct = await Run(rom);
        var folder = await Run(Path.GetDirectoryName(rom)!);
        Assert.True(direct.Code == 0, direct.Error);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = direct.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(12, rows.Length);
        Assert.Equal(12, rows.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("hawk\tTony Hawk", rows);
        Assert.Contains("mullen\tRodney Mullen", rows);
    }

    [CorpusFact]
    public void SelectionResolvesTheRequestedProAndRetainsItsGeometry()
    {
        var rom = Cartridge();
        var token = TestContext.Current.CancellationToken;
        NdsCartridgeInputs.Run(inputs =>
        {
            var roster = Assert.IsType<NdsSkaterRoster>(NdsSkaterRoster.Open(rom, inputs, token));
            var actor = roster.Select("MULLEN");
            Assert.Equal("mullen", actor.Id);
            Assert.Equal("Rodney Mullen", actor.DisplayName);
            Assert.NotEqual(roster.Select("hawk").Source.EntryName, actor.Source.EntryName);
            using var geometry = actor.Source.OpenRead(token);
            Assert.NotEqual(-1, geometry.ReadByte());
            Assert.Throws<InvalidDataException>(() => roster.Select("missing"));
            return true;
        });
    }

    [CorpusFact]
    public async Task SelectedProsOriginalGeometryAndTexturesAreWrittenUnderTheRosterId()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-skater-");
        try
        {
            var result = await Run(Cartridge(), "ProTony", "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var path = Assert.Single(Directory.GetFiles(directory.FullName, "*.glb"));
            Assert.Equal("hawk.glb", Path.GetFileName(path));
            var model = ModelRoot.Load(path);
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("body_mesh_", StringComparison.Ordinal));
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("board_mesh_", StringComparison.Ordinal));
            // First GX normal after applying the authored vector matrix at bind, rotated into model space.
            CheckNormal("body_mesh_000", new Vector3(73, -326, -388));
            CheckNormal("board_mesh_000", new Vector3(-1, -507, 78));
            void CheckNormal(string meshName, Vector3 direction)
            {
                var mesh = Assert.Single(model.LogicalMeshes, item => item.Name == meshName);
                var normals = Assert.Single(mesh.Primitives).GetVertexAccessor("NORMAL").AsVector3Array();
                Assert.Contains(normals, normal => Vector3.Distance(normal, Vector3.Normalize(direction)) < 1e-5f);
            }
            Assert.NotEmpty(model.LogicalTextures);
            Assert.NotEmpty(model.LogicalSkins);
            Assert.Equal("Skater selection", Assert.Single(model.LogicalAnimations).Name);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void FolderContainingOnlyAnUnrelatedRomFallsThroughToExistingRosterHandlers()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-skater-fallback-");
        try
        {
            File.WriteAllBytes(Path.Combine(directory.FullName, "unrelated.nds"), []);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.False(NdsSkaterExportCommand.TryRun(directory.FullName, null, output,
                _ => Assert.Fail("Unrelated cartridge reached the writer."), TestContext.Current.CancellationToken));
            Assert.Empty(output.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task DirectBlendWritesTheNonrigidSelectionRig()
    {
        var blender = BlenderLocator.Resolve(null, out var reason);
        Assert.SkipWhen(blender is null, reason ?? "Blender is unavailable.");
        var directory = Directory.CreateTempSubdirectory("nmt-ds-selection-blend-");
        try
        {
            var result = await Run(Cartridge(), "hawk", "--format", "blend", "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var output = Assert.Single(directory.GetFiles("*.blend"));
            Assert.Equal("hawk.blend", output.Name);
            await CheckPosedTorsoNormals(blender, output.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckPosedTorsoNormals(string blender, string blendPath)
    {
        // These pairs meet at the same shirt vertex. Each pair has one lighting direction
        // in the retail GX display list, even though its corners belong to separate faces.
        const string check = """
            import bpy, math
            from mathutils import Vector

            for frame, corners, normal in (
                (0, (176, 230), (-0.602050, -0.519952, 0.605959)),
                (43, (173, 469), (-0.171832, -0.982178, 0.076153)),
            ):
                bpy.context.scene.frame_set(frame)
                torso = bpy.data.objects['body_mesh_001'].evaluated_get(bpy.context.evaluated_depsgraph_get())
                transform = torso.matrix_world.to_3x3().inverted().transposed()
                for corner in corners:
                    actual = transform @ torso.data.corner_normals[corner].vector
                    error = math.degrees(actual.angle(Vector(normal)))
                    assert error < 0.5, f"Frame {frame}, shirt corner {corner}: {error:.2f} degrees from GX"
            """;
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in new[] { "--background", blendPath, "-t", "1", "--python-exit-code", "1", "--python-expr", check })
        {
            start.ArgumentList.Add(argument);
        }
        var options = new MediaProcessOptions(maximumStandardOutputBytes: 64 * 1024, diagnosticName: "DS posed normal check")
        {
            ExecutionLimits = new MediaProcessExecutionLimits(TimeSpan.FromMinutes(1))
        };
        var result = await MediaProcessRunner.RunAsync(start, options, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError + Environment.NewLine +
            System.Text.Encoding.UTF8.GetString(result.StandardOutput.Span));
    }

    private string Cartridge()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "The original DS cartridge is unavailable.");
        return path;
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = error, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
