// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ProvingGroundPs3LevelCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailInstallListsNamedRegionsAndAnExplicitPackageSelectsOnlyItsRegion()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)");
        var bedroom = Path.Combine(root, "PS3_GAME", "USRDIR", "DATA", "ZONES", "Z_BEDROOM.PAK.PS3");
        Assert.SkipWhen(!File.Exists(bedroom), "The retail Proving Ground PS3 install is unavailable.");
        var regions = await Run(root);
        Assert.Equal(0, regions.Code);
        var rows = regions.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, rows.Length);
        Assert.Contains(rows, row => row.StartsWith("Your Skate Lounge\tz_crib\t", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Contains("\tz_bw_bridge\t", StringComparison.OrdinalIgnoreCase));
        var bedroomRow = Assert.Single(rows, row => row.Contains("\tz_bedroom\t", StringComparison.OrdinalIgnoreCase));

        var direct = await Run(bedroom);
        Assert.Equal(0, direct.Code);
        Assert.Equal(bedroomRow, direct.Output.TrimEnd());
        var wrongRegion = await Run(bedroom, "z_bw_bridge");
        Assert.NotEqual(0, wrongRegion.Code);
    }

    [CorpusFact]
    public async Task SecondaryBridgeSceneDoesNotAdvertiseThePark()
    {
        var secondary = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "ZONES", "Z_BW_BRIDGE.PAK", "19CD9F68.scn.ps3");
        Assert.SkipWhen(!File.Exists(secondary), "The expanded retail PS3 scene is unavailable.");
        var result = await Run(secondary);
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain("\tz_bw_bridge\t", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(int Code, string Output)> Run(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", ..arguments]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = output, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString());
    }
}
