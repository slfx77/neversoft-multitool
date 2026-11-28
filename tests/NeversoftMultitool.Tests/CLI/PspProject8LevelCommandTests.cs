// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PspProject8LevelCommandTests(TestPaths paths)
{
    private const string Final = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";

    [CorpusTheory]
    [InlineData(Final, "")]
    [InlineData("Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)", "PSP_GAME/USRDIR/datap.wad")]
    public async Task ListsRetailCareerAndClassicParks(string build, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The retail Project 8 PSP installation is unavailable.");
        var input = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), relative);
        Assert.SkipUnless(Directory.Exists(input) || File.Exists(input), "The retail Project 8 PSP input is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", input]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);

        Assert.True(code == 0, error.ToString());
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(15, rows.Length);
        Assert.Equal("TRAINING\tZ_Training\tz_training.psp_level", rows[0], ignoreCase: true);
        Assert.Equal("Chicago\tZ_CH\tz_ch.psp_level", rows[8], ignoreCase: true);
        Assert.Equal("The Ruins\tZ_SV2\tz_sv2.psp_level", rows[^1], ignoreCase: true);
        Assert.DoesNotContain(rows, row => row.StartsWith("Marseilles\t", StringComparison.OrdinalIgnoreCase));
    }

    [CorpusFact]
    public void SelectingASkyCannotSubstituteAnotherParkForExport()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The retail Project 8 PSP installation is unavailable.");
        var sky = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Final),
            "PSP_GAME/USRDIR/datap/skies/testlevel_sky/testlevel_sky.psp_level");
        Assert.SkipUnless(File.Exists(sky), "The retail Project 8 PSP sky is unavailable.");
        Assert.Throws<InvalidDataException>(() => LevelMeshCommand.FindPspParks(sky, TestContext.Current.CancellationToken, out _));
    }
}
