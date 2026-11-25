// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4Ps2ShopCommandTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    [CorpusFact]
    public async Task InstallAndDiscListTheSameNamedOutfit()
    {
        var disc = FindDisc();
        var packed = await Invoke("mesh", "skater", disc);
        var folder = await Invoke("mesh", "skater", Path.GetDirectoryName(disc)!);
        Assert.True(packed.Code == 0, packed.Error);
        Assert.Equal(packed, folder);
        Assert.Contains("jango\tJango Fett", packed.Output.Split(Environment.NewLine));
        var unknown = await Invoke("mesh", "skater", disc, "missing_outfit");
        Assert.Equal(1, unknown.Code);
        Assert.Contains("missing_outfit", unknown.Error, StringComparison.Ordinal);
    }

    [CorpusFact]
    public async Task PackedOutfitExportsAnEditableShopIdle()
    {
        var disc = FindDisc();
        var output = Directory.CreateTempSubdirectory("nmt-ps2-shop-");
        try
        {
            var result = await Invoke("mesh", "skater", disc, "JANGO", "--format", "glb", "-o", output.FullName);
            Assert.True(result.Code == 0, result.Error);
            var glb = ModelRoot.Load(Path.Combine(output.FullName, "jango.glb"));
            var idle = Assert.Single(glb.LogicalAnimations);
            Assert.Equal("Idle_Jango", idle.Name);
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
