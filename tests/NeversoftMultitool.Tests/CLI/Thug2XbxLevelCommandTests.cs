// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thug2XbxLevelCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("qb_scripts.prx", 15, "Training", "TR")]
    [InlineData("DJscn.prx", 1, "Downhill Jam", "DJ")]
    public async Task SelectedOriginalXboxPackageListsOnlyItsParks(string package, int count, string first, string stem)
    {
        const string release = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
        var game = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(release));
        var input = FileSystemAssetSource.FindRelativeFile(game, $"data/pre/{package}");
        Assert.SkipWhen(input == null, "The original Xbox park packages are unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", input]);
        var result = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(result == 0, error.ToString());
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count, rows.Length);
        Assert.Equal($"{first}\t{stem}\t{stem}.scn.xbx", rows[0], ignoreCase: true);
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)", "", 15)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-5, PC - Final)", "Installed/Tony Hawk's Underground 2/Game", 30)]
    public async Task ListsEachAvailableParkVariantOnceInMenuOrder(string build, string relative, int count)
    {
        var directory = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), relative);
        Assert.SkipWhen(!Directory.Exists(directory), "The retail Underground 2 installation is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", directory]);
        Assert.Empty(parsed.Errors);
        var result = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(result == 0, error.ToString());
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count, rows.Length);
        Assert.Equal("Training\tTR\tTR.scn.xbx", rows[0], ignoreCase: true);
        var last = count == 30 ? "Airport\tAP_net\tAP_net.scn.xbx" : "Airport\tAP\tAP.scn.xbx";
        Assert.Equal(last, rows[^1], ignoreCase: true);
        Assert.Equal(count, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
