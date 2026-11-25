// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps3Ps2LevelCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    [CorpusTheory]
    [InlineData("")]
    [InlineData("SKATE3.WAD")]
    public async Task ListsThirteenDistinctRuntimeScenesInMenuOrder(string selection)
    {
        var (code, output, error) = await Run(selection);
        Assert.True(code == 0, error);
        var rows = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(13, rows.Length);
        Assert.Equal("Foundry\tFoun\tFoun.bsp", rows[0], ignoreCase: true);
        Assert.Equal("Tutorials\tTut\tTut.bsp", rows[^1], ignoreCase: true);
        Assert.Equal(13, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [CorpusFact]
    public async Task TutorialsExportFromTheDiscIncludesTheSeparatelyPackagedSky()
    {
        var output = Directory.CreateTempSubdirectory("nmt-thps3-park-");
        try
        {
            var (code, _, error) = await Run("SKATE3.WAD", "Tutorials", "--format", "glb", "-o", output.FullName);
            Assert.True(code == 0, error);
            var file = Assert.Single(output.EnumerateFiles("*.glb"));
            Assert.Equal("Tut.glb", file.Name, ignoreCase: true);
            var model = ModelRoot.Load(file.FullName);
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
            Assert.Contains(model.LogicalMeshes, mesh => !mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private async Task<(int Code, string Output, string Error)> Run(string selection, params string[] args)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The original THPS3 PS2 install is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build));
        Assert.SkipUnless(File.Exists(Path.Combine(install, "SKATE3.WAD")), "The original THPS3 PS2 disc is unavailable.");
        var input = Path.Combine(install, selection);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", input, .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var config = new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false };
        var code = await parsed.InvokeAsync(config, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
