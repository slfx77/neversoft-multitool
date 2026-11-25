// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4Ps2ShopCommandTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    [CorpusFact]
    public async Task InstallAndDiscListTheSameStockAppearances()
    {
        var disc = FindDisc();
        var packed = await Invoke("mesh", "skater", disc);
        var folder = await Invoke("mesh", "skater", Path.GetDirectoryName(disc)!);
        Assert.True(packed.Code == 0, packed.Error);
        Assert.Equal(packed, folder);
        var rows = packed.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')).ToDictionary(columns => columns[0], columns => columns[1]);
        string[] appearances = ["hawk", "burnquist", "caballero", "campbell", "glifberg", "koston", "lasek", "margera",
            "mullen", "reynolds", "rowley", "steamer", "thomas", "vallely", "eddie", "jenna", "jango"];
        Assert.All(appearances, id => Assert.True(rows.ContainsKey(id), id));
        Assert.Equal("Jango Fett", rows["jango"]);
        var unknown = await Invoke("mesh", "skater", disc, "missing_outfit");
        Assert.Equal(1, unknown.Code);
        Assert.Contains("missing_outfit", unknown.Error, StringComparison.Ordinal);
    }

    [CorpusTheory]
    [InlineData("JANGO", "Idle_Jango")]
    [InlineData("STEAMER", "StandIdleA")]
    public async Task PackedOutfitExportsAnEditableShopIdle(string id, string action)
    {
        ArgumentNullException.ThrowIfNull(id);
        var disc = FindDisc();
        var output = Directory.CreateTempSubdirectory("nmt-ps2-shop-");
        try
        {
            var result = await Invoke("mesh", "skater", disc, id, "--format", "glb", "-o", output.FullName);
            Assert.True(result.Code == 0, result.Error);
            var glb = ModelRoot.Load(Path.Combine(output.FullName, id.ToLowerInvariant() + ".glb"));
            var idle = Assert.Single(glb.LogicalAnimations);
            Assert.Equal(action, idle.Name);
            Assert.NotEmpty(idle.Channels);
            Assert.NotEmpty(glb.LogicalImages);
            var draws = glb.LogicalNodes.Where(node => node.Mesh != null).ToArray();
            Assert.NotEmpty(draws);
            Assert.All(draws, node => Assert.Equal(50, node.Skin?.JointsCount));
            Assert.True(draws.Sum(node => node.Mesh!.Primitives.Count) >= 2);
        }
        finally
        {
            output.Delete(true);
        }
    }

    private string FindDisc()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS4 PS2 retail disc is unavailable.");
        var disc = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Retail), "SKATE4.WAD");
        Assert.SkipWhen(!File.Exists(disc), "The THPS4 PS2 retail disc is unavailable.");
        return disc;
    }

    private static async Task<(int Code, string Output, string Error)> Invoke(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = Program.BuildRootCommand().Parse(arguments);
        Assert.Empty(command.Errors);
        var code = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
