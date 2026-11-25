// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThugPs2LevelCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";

    [CorpusTheory]
    [InlineData("")]
    [InlineData("SKATE5/Scripts/game/Levels.qb")]
    [InlineData("SKATE5.WAD")]
    public async Task ListsBothOriginalVariantsFromSelectedInstallOrDisc(string source)
    {
        var result = await Run(FindSource(source));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        var rows = result.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(38, rows.Length);
        Assert.Contains(rows, row => row.Equals("New Jersey\tNJ\tNJ.geom.ps2", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rows, row => row.Equals("New Jersey\tNJ_net\tNJ_net.geom.ps2", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(rows.Length, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [CorpusTheory]
    [InlineData("")]
    [InlineData("DATAP")]
    [InlineData("DATAP/scripts/game/levels.qb")]
    [InlineData("DATAP.WAD")]
    public async Task Underground2ListsFifteenParksWithBothSceneChoicesInMenuOrder(string relative)
    {
        const string build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
        var executable = paths.FindSampleFile(build, "SLUS_209.65");
        Assert.SkipWhen(executable is null, "The Underground 2 PS2 retail installation is unavailable.");
        var source = Path.Combine(Path.GetDirectoryName(executable)!, relative);
        Assert.SkipWhen(!Directory.Exists(source) && !File.Exists(source), "The selected Underground 2 source is unavailable.");
        var result = await Run(source);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Empty(result.Error);
        var rows = result.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(30, rows.Length);
        Assert.Equal("Training\tTR\ttr.geom.ps2", rows[0], ignoreCase: true);
        Assert.Equal("The Triangle\tSE2_net\tse2_net.geom.ps2", rows[17], ignoreCase: true);
        Assert.Equal("Airport\tAP_net\tap_net.geom.ps2", rows[^1], ignoreCase: true);
        Assert.Equal(rows.Length, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [CorpusTheory]
    [InlineData("SKATE5", "Skateshop", "mainmenu")]
    [InlineData("SKATE5.WAD", "TestLevel_net", "TestLevel_net")]
    public async Task ExportsOrdinaryTitleOrExplicitNetworkStem(string source, string selector, string stem)
    {
        var path = FindSource(source);
        var directory = Directory.CreateTempSubdirectory("nmt-thug-park-");
        try
        {
            var result = await Run(path, selector, "--format", "glb", "-o", directory.FullName);
            Assert.True(result.ExitCode == 0, result.Error);
            var file = Assert.Single(directory.EnumerateFiles("*.glb"));
            Assert.Equal(stem + ".glb", file.Name, ignoreCase: true);
            var scene = ModelRoot.Load(file.FullName);
            Assert.Contains(scene.LogicalMeshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task PartialInstallListsAndExportsLooseSceneWithDamagedSiblingDisc()
    {
        var original = FindSource("SKATE5");
        var scratch = Directory.CreateTempSubdirectory("nmt-thug-partial-");
        try
        {
            foreach (var relative in new[] { "Scripts/game/Levels.qb", "Levels/mainmenu/mainmenu.geom.ps2" })
            {
                var copy = Path.Combine(scratch.FullName, "SKATE5", relative);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(Path.Combine(original, relative), copy);
            }
            var wad = Path.Combine(scratch.FullName, "SKATE5.WAD");
            File.WriteAllBytes(wad, [0]);
            File.WriteAllBytes(Path.ChangeExtension(wad, ".HED"), [0]);
            var list = await Run(scratch.FullName);
            Assert.Equal(0, list.ExitCode);
            Assert.Equal("Skateshop\tmainmenu\tmainmenu.geom.ps2", list.Output.TrimEnd(), ignoreCase: true);

            var output = Path.Combine(scratch.FullName, "export");
            var selected = await Run(scratch.FullName, "Skateshop", "-o", output);
            Assert.True(selected.ExitCode == 0, selected.Error);
            Assert.True(File.Exists(Path.Combine(output, "mainmenu.glb")));
            var invalidDisc = await Run(wad);
            Assert.Equal(1, invalidDisc.ExitCode);
            Assert.Empty(invalidDisc.Output);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private string FindSource(string relative)
    {
        var executable = paths.FindSampleFile(Build, "SLUS_207.31");
        Assert.SkipWhen(executable is null, "The THUG PS2 retail installation is unavailable.");
        var source = Path.Combine(Path.GetDirectoryName(executable)!, relative);
        Assert.SkipWhen(!Directory.Exists(source) && !File.Exists(source), "The selected THUG PS2 source is unavailable.");
        return source;
    }

    private static async Task<(int ExitCode, string Output, string Error)> Run(string source, params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", source, .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var config = new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false };
        var exit = await parsed.InvokeAsync(config, TestContext.Current.CancellationToken);
        return (exit, output.ToString(), error.ToString());
    }
}
