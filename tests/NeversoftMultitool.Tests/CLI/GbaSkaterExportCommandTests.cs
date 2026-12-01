// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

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
