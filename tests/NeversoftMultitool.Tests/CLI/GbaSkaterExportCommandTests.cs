// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbaSkaterExportCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Pro Skater 2", "2001-6-11", "USA, Europe", 15, "13_spider_man\tSpider-Man")]
    [InlineData("Pro Skater 3", "2002-1-12", "USA, Europe", 16, "11_elissa_steamer\tElissa Steamer")]
    [InlineData("Pro Skater 4", "2002-10-23", "USA, Europe", 18, "17_roger\tRoger")]
    [InlineData("Underground", "2003-10-27", "USA, Europe", 17, "16_mike_vallely\tMike Vallely")]
    [InlineData("Underground 2", "2004-10-4", "USA, Europe", 10, "09_wee_bones\tWee-Bones")]
    [InlineData("American Sk8land", "2005-10", "USA", 8, "07_tony_alva\tTony Alva")]
    [InlineData("Downhill Jam", "2006-10-24", "USA", 24, "23_rider\tCustom rider 23")]
    public async Task RomAndInstallListTheOriginalRoster(string game, string date, string region,
        int count, string expectedRow)
    {
        var rom = Cartridge(game, date, region);
        var direct = await Run(rom);
        var folder = await Run(Path.GetDirectoryName(rom)!);
        Assert.True(direct.Code == 0, direct.Error);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = direct.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count, rows.Length);
        Assert.Contains(expectedRow, rows);
        Assert.Distinct(rows.Select(row => row.Split('\t')[0]), StringComparer.OrdinalIgnoreCase);
        if (game == "Pro Skater 3")
        {
            Assert.Equal("00_tony_hawk\tTony Hawk", rows[0]);
            Assert.Equal("16_mindy\tMindy", rows[^1]);
            Assert.DoesNotContain(rows, row => row.StartsWith("13_", StringComparison.Ordinal));
        }
    }

    [CorpusFact]
    public async Task CustomSlotIsUnavailableForThps3()
    {
        var missing = await Run(Cartridge(), "13_custom");
        Assert.Equal(1, missing.Code);
        Assert.Contains("13_custom", missing.Error, StringComparison.Ordinal);
    }

    [CorpusTheory]
    [InlineData("glb")]
    [InlineData("blend")]
    public async Task ExportUsesTheSelectedStartingOutfitAndCanonicalFileName(string format)
    {
        var rom = Cartridge();
        if (format == "blend")
        {
            Assert.SkipWhen(BlenderLocator.Resolve(null, out var reason) is null, reason ?? "Blender unavailable.");
        }
        var directory = Directory.CreateTempSubdirectory("nmt-gba-skater-");
        try
        {
            var input = format == "glb" ? rom : Path.GetDirectoryName(rom)!;
            var result = await Run(input, "11_ELISSA_STEAMER", "--format", format, "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var output = Assert.Single(directory.GetFiles("*." + format));
            Assert.Equal("11_elissa_steamer." + format, output.Name);
            Assert.True(output.Length > 0);
            if (format == "glb")
            {
                var model = ModelRoot.Load(output.FullName);
                Assert.Contains(model.LogicalMeshes, mesh => mesh.Name == "Elissa Steamer" && mesh.Primitives.Count > 0);
                Assert.Single(model.LogicalImages);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task NamedRiderListsOriginalSlotsAndRefusesEmptyOrMissingClips()
    {
        var rom = Cartridge();
        const string rider = "11_elissa_steamer";
        var listed = await Run(rom, rider, "--list-gba-animations");
        Assert.True(listed.Code == 0, listed.Error);
        var rows = listed.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(232, rows.Length); // The retail table contains 239 slots and seven authored-empty entries.
        Assert.Contains("226\tanim_226\t39", rows);
        Assert.DoesNotContain(rows, row => row.StartsWith("62\t", StringComparison.Ordinal));
        Assert.Equal(listed.Output, (await Run(Path.GetDirectoryName(rom)!, rider, "--list-gba-animations")).Output);

        const string prefix = "nmt-gba-clip-refusals-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            foreach (var index in new[] { "62", "239" })
            {
                var refused = await Run(rom, rider, "--gba-animation", index, "-o", directory.FullName);
                Assert.Equal(1, refused.Code);
                Assert.Contains($"slot {index} is empty or unavailable", refused.Error, StringComparison.Ordinal);
                Assert.Contains("--list-gba-animations", refused.Error, StringComparison.Ordinal);
            }
            Assert.Empty(directory.EnumerateFileSystemInfos());
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }
    }

    [Fact]
    public async Task AnimationOptionsRefuseNonGbaSourcesMissingIdsAndConflictingSelection()
    {
        var source = Path.Combine(Path.GetTempPath(), "non-gba.nds");
        var nonGba = await Run(source, "hawk", "--gba-animation", "226");
        Assert.Equal(1, nonGba.Code);
        Assert.Contains("require a supported Game Boy Advance cartridge", nonGba.Error, StringComparison.Ordinal);
        var missingId = await Run(source, "--list-gba-animations");
        Assert.Equal(1, missingId.Code);
        Assert.Contains("Select a GBA skater ID", missingId.Error, StringComparison.Ordinal);
        var conflict = await Run(source, "hawk", "--list-gba-animations", "--gba-animation", "226");
        Assert.Equal(1, conflict.Code);
        Assert.Contains("Choose either --list-gba-animations or --gba-animation", conflict.Error, StringComparison.Ordinal);
    }

    [CorpusTheory]
    [InlineData("glb")]
    [InlineData("blend")]
    public async Task NamedRiderExportsTheSelectedClipWithEachWriter(string format)
    {
        var rom = Cartridge();
        string? blender = null;
        if (format == "blend")
        {
            blender = BlenderLocator.Resolve(null, out var reason);
            Assert.SkipWhen(blender is null, reason ?? "Blender unavailable.");
        }
        const string prefix = "nmt-gba-skater-animation-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var input = blender is null ? rom : Path.GetDirectoryName(rom)!;
            var result = await Run(input, "11_elissa_steamer", "--gba-animation", "226",
                "--format", format, "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var output = Assert.Single(directory.EnumerateFiles());
            Assert.Equal("11_elissa_steamer__anim_226." + format, output.Name);
            Assert.Contains(output.FullName, result.Output, StringComparison.Ordinal);
            if (blender is null)
            {
                var model = ModelRoot.Load(output.FullName);
                Assert.Equal("anim_226", Assert.Single(model.LogicalAnimations).Name);
                Assert.Contains(model.LogicalMeshes, mesh => mesh.Name == "Elissa Steamer" &&
                    mesh.Primitives.Any(primitive => primitive.MorphTargetsCount > 0));
                Assert.Single(model.LogicalImages);
            }
            else
            {
                await CheckBlendMorphAction(blender, output.FullName);
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }
    }

    [CorpusFact]
    public async Task ProtectedBlendDestinationIsRefusedBeforeEitherWriterRuns()
    {
        var rom = Cartridge();
        const string prefix = "nmt-gba-clip-protection-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var protectedDestination = Path.Combine(directory.FullName, "11_elissa_steamer__anim_226.blend");
            File.Copy(rom, protectedDestination);
            var result = await Run(rom, "11_elissa_steamer", "--gba-animation", "226",
                "--format", "both", "-o", directory.FullName);
            Assert.Equal(1, result.Code);
            Assert.Contains("protected source file", result.Error, StringComparison.Ordinal);
            Assert.Equal(protectedDestination, Assert.Single(directory.EnumerateFiles()).FullName);
            Assert.Equal(new FileInfo(rom).Length, new FileInfo(protectedDestination).Length);
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static async Task CheckBlendMorphAction(string blender, string blendPath)
    {
        const string check = """
            import bpy
            keysets = [keys for keys in bpy.data.shape_keys if "anim_226_f4677" in keys.key_blocks]
            assert keysets
            assert any(action.name.startswith("anim_226") for action in bpy.data.actions)
            assert any(
                (vertex.co - basis.co).length_squared > 0
                for keys in keysets
                for vertex, basis in zip(keys.key_blocks["anim_226_f4677"].data, keys.key_blocks[0].data)
            )
            """;
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var argument in new[] { "--background", blendPath, "-t", "1", "--python-exit-code", "1", "--python-expr", check })
        {
            start.ArgumentList.Add(argument);
        }
        var options = new MediaProcessOptions(maximumStandardOutputBytes: 64 * 1024, diagnosticName: "GBA skater morph check")
        {
            ExecutionLimits = new MediaProcessExecutionLimits(TimeSpan.FromMinutes(1))
        };
        var result = await MediaProcessRunner.RunAsync(start, options, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError + Environment.NewLine +
            System.Text.Encoding.UTF8.GetString(result.StandardOutput.Span));
    }

    [CorpusFact]
    public async Task FolderWithTwoAdmittedRomsReportsBoth()
    {
        var rom = Cartridge();
        var directory = Directory.CreateTempSubdirectory("nmt-gba-rosters-");
        try
        {
            File.Copy(rom, Path.Combine(directory.FullName, "first.gba"));
            File.Copy(rom, Path.Combine(directory.FullName, "second.GBA"));
            var result = await Run(directory.FullName);
            Assert.Equal(1, result.Code);
            Assert.Contains("first.gba", result.Error, StringComparison.Ordinal);
            Assert.Contains("second.GBA", result.Error, StringComparison.Ordinal);
            Assert.Equal(string.Empty, result.Output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private string Cartridge(string game = "Pro Skater 3", string date = "2002-1-12", string region = "USA, Europe")
    {
        var title = $"Tony Hawk's {game}";
        var rom = paths.FindSampleFile($"{title} ({date}, GBA - Final)", $"{title} ({region}).gba");
        Assert.SkipWhen(rom == null, $"Retail {title} GBA cartridge unavailable.");
        return rom;
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
