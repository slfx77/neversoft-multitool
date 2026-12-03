// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Tests.CLI;

public sealed class QbRailNodeCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task ReadsRetailRailLinksFromTheExactMissionEntryAndLooseTable()
    {
        const string thawPs2 = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        const string mission = "DATAP/missions/worldzones/m_zbhgaps4/m_zbhgaps4_gameplay/m_zbhgaps4_gameplay.pak";
        var pak = RetailPath(thawPs2, mission + ".ps2");
        var loose = RetailPath(thawPs2, mission + "/mission.rnb");
        var packedExport = await RunRails(pak, "--entry", "mission.rnb");
        Assert.Equal(packedExport, await RunRails(loose));

        using var exported = JsonDocument.Parse(packedExport);
        var table = exported.RootElement;
        Assert.Equal("little", table.GetProperty("byteOrder").GetString());
        Assert.Equal(0, table.GetProperty("headerWord04").GetInt32());
        var entries = table.GetProperty("entries");
        Assert.Equal(12, entries.GetArrayLength());
        Assert.Equal("TRG_Veh_pickup_Rail07", entries[0].GetProperty("nodeName").GetString(), ignoreCase: true);
        Assert.Equal("TERRAIN_GRINDMETAL", entries[0].GetProperty("terrainName").GetString(), ignoreCase: true);
        Assert.Equal("0x00000604", entries[0].GetProperty("flags").GetString());
        Assert.Equal(5, entries[0].GetProperty("link50").GetInt32());
        Assert.Equal(0, entries[5].GetProperty("link54").GetInt32());
        Assert.StartsWith("6041F5EFDD4202CC00000016", table.GetProperty("trailerHex").GetString(), StringComparison.Ordinal);
    }

    [CorpusFact]
    public async Task PreservesStoredDirectedLinksInRetailMission()
    {
        const string thawPc = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";
        const string mission = "Installed/program files/Aspyr Media, Inc/THAW/Game/data/missions/worldzones/" +
                               "M_ZOICounter/m_zoicounter_gameplay/m_zoicounter_gameplay.pak/mission.rnb";
        var input = RetailPath(thawPc, mission);
        using var exported = JsonDocument.Parse(await RunRails(input));
        var table = exported.RootElement;
        Assert.Equal(1, table.GetProperty("headerWord04").GetInt32());
        var entries = table.GetProperty("entries");
        Assert.Equal(207, entries.GetArrayLength());
        Assert.Equal(93, entries[18].GetProperty("link50").GetInt32());
        Assert.Equal(71, entries[18].GetProperty("link54").GetInt32());
        Assert.Equal(2, entries[93].GetProperty("link54").GetInt32());
    }

    [Fact]
    public void PreservesShortHeaderAndRejectsAnOutOfRangeLink()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = new byte[4 + 96];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 1);
        foreach (var lane in new[] { 0x0C, 0x1C, 0x2C })
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4 + lane), 1);
        }
        var table = QbRailNodeTable.Read(bytes, token);
        Assert.Null(table.HeaderWord04);
        Assert.Null(Assert.Single(table.Entries).Link50);
        Assert.Equal(8, table.Trailer.Length);

        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + 0x50), 1);
        Assert.Throws<InvalidDataException>(() => QbRailNodeTable.Read(bytes, token));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + 0x40), 0x200);
        Assert.Throws<InvalidDataException>(() => QbRailNodeTable.Read(bytes, token));
    }

    private string RetailPath(string build, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THAW retail corpus is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), relative);
        Assert.SkipUnless(File.Exists(path), "The selected THAW RNB fixture is unavailable.");
        return path;
    }

    private static async Task<string> RunRails(string path, params string[] options)
    {
        var parsed = Program.BuildRootCommand().Parse(["qb", "rails", path, "--resolve-names", .. options]);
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
        return output.ToString();
    }
}
