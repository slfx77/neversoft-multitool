// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Tests.CLI;

public sealed class QbNodePrefixCommandTests(TestPaths paths)
{
    private const string ThawPs2 = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string ThawGameCube = "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";

    [CorpusFact]
    public async Task ReadsTheEncodedSubsetFromTheOriginalSantaMonicaPak()
    {
        var input = RetailPath(ThawPs2, "DATAP/worlds/worldzones/z_sm/z_sm.pak.ps2");
        var parsed = Program.BuildRootCommand().Parse(["qb", "prefixes", input, "--entry", "0008E6A0.pfx", "--resolve-names"]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());

        using var exported = JsonDocument.Parse(output.ToString());
        var index = exported.RootElement;
        Assert.Equal("little", index.GetProperty("byteOrder").GetString());
        Assert.Equal("0x65E95FC8", index.GetProperty("nodeArrayKey").GetString());
        Assert.Equal("Z_SM_NodeArray", index.GetProperty("nodeArrayKeyName").GetString(), ignoreCase: true);
        var entries = index.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(1139, entries.Length);
        var entry = Assert.Single(entries, item => item.GetProperty("prefixKey").GetString() == "0x00157D19");
        // The original QB contains four nodes beginning with Z_SM_TripleSetQP. The PFX selects one.
        Assert.Equal(4150, Assert.Single(entry.GetProperty("nodeIndices").EnumerateArray()).GetInt32());
    }

    [CorpusFact]
    public void PreservesEquivalentMembershipAcrossPlatformByteOrders()
    {
        const string mission = "missions/worldzones/m_zoicounter/m_zoicounter_gameplay/";
        var little = RetailPath(ThawPs2, "DATAP/" + mission + "m_zoicounter_gameplay.pak/mission.pfx");
        var big = RetailPath(ThawGameCube, mission + "m_zoicounter_gameplay.apk/" + mission + "m_zoicounter_gameplay.pfx.pfx.ngc");
        var token = TestContext.Current.CancellationToken;
        var ps2 = QbNodePrefixIndex.Read(File.ReadAllBytes(little), null, token);
        var gameCube = QbNodePrefixIndex.Read(File.ReadAllBytes(big), true, token);
        Assert.False(ps2.IsBigEndian);
        Assert.True(gameCube.IsBigEndian);
        Assert.Equal(0x4D4FF38Fu, ps2.NodeArrayKey);
        Assert.Equal(ps2.NodeArrayKey, gameCube.NodeArrayKey);
        Assert.Equal(32, ps2.Entries.Length);
        Assert.Equal(ps2.Entries.Select(entry => (entry.Key, entry.ByteOffset)),
            gameCube.Entries.Select(entry => (entry.Key, entry.ByteOffset)));
        Assert.Equal(ps2.Entries.SelectMany(entry => entry.NodeIndices.ToArray()),
            gameCube.Entries.SelectMany(entry => entry.NodeIndices.ToArray()));
    }

    [Fact]
    public void RejectsAnOutOfRangeDescriptor()
    {
        byte[] file = [1, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 5, 0];
        Assert.Throws<InvalidDataException>(() => QbNodePrefixIndex.Read(file, false, TestContext.Current.CancellationToken));
    }

    private string RetailPath(string build, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THAW retail corpus is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), relative);
        Assert.SkipUnless(File.Exists(path), "The selected THAW PFX fixture is unavailable.");
        return path;
    }
}
