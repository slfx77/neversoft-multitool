// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Ps2ShadowPacketCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Cutscene = "DATAP/cutscenes/bh_11/ps2/bh_11_main/";

    [Fact]
    public void ShadowPacketInspectionIsRegisteredUnderThePublicMeshCommand()
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "shadow-packet", "packet.shd", "--records"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal("shadow-packet", parsed.CommandResult.Command.Name);
    }

    [CorpusFact]
    public async Task RetailPackedAndLoosePacketsRetainTheSameBatchRecords()
    {
        var loose = RetailPath(Cutscene + "bh_11_main.pak/000C9680.shd");
        var package = RetailPath(Cutscene + "bh_11_main.pak.ps2");
        var archive = ArchiveAssetBackend.TryOpen(package);
        using var owner = archive?.FileSystem;
        Assert.NotNull(archive);
        var member = Assert.Single(archive.Entries, entry =>
            entry.PakTypeHash == 0x2F1A6A09 && entry.PakAssetChecksum == 0x032F5B8D);
        Assert.Equal(0u, member.PakFullNameChecksum);
        Assert.Equal(0x000C9680, member.Offset);
        Assert.Equal(0x11B0, member.Size);

        var looseJson = await Invoke(loose, "--records");
        var packedJson = await Invoke(package, "--entry", member.FullName, "--records");
        Assert.Equal(looseJson, packedJson);
        using var json = JsonDocument.Parse(looseJson);
        var report = json.RootElement;
        Assert.Equal("V4_16", report.GetProperty("unpack").GetString());
        Assert.Equal(8, report.GetProperty("trailingPaddingBytes").GetInt32());
        var batches = report.GetProperty("batches");
        Assert.Equal(20, batches.GetArrayLength());
        Assert.Equal(24, batches[0].GetProperty("commandOffset").GetInt32());
        Assert.Equal(36, batches[0].GetProperty("recordCount").GetInt32());
        Assert.Equal(new uint[] { 487, 951, 65488, 57372 }, ReadFirstRecord(batches));
    }

    [CorpusFact]
    public async Task RetailWidePacketRetainsAllFourThirtyTwoBitLanes()
    {
        var path = RetailPath("DATAP/worlds/worldzones/z_sr/z_sr.pak/000ABE00.shd");
        using var json = JsonDocument.Parse(await Invoke(path, "--records"));
        var report = json.RootElement;
        Assert.Equal("V4_32", report.GetProperty("unpack").GetString());
        Assert.Equal(65, report.GetProperty("recordCount").GetInt32());
        Assert.Equal(4, report.GetProperty("trailingPaddingBytes").GetInt32());
        var batches = report.GetProperty("batches");
        Assert.Equal(3, batches.GetArrayLength());
        Assert.Equal(new uint[] { 3246850048, 1064304640, 3187671040, 1065402368 }, ReadFirstRecord(batches));
    }

    [Fact]
    public void RejectsABatchWithAMissingDispatch()
    {
        var data = new byte[48];
        "SHDWPS2 TEST"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0x60000001);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 0x00010001);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 0x04000001);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 0x6D018000);
        using var input = new MemoryStream(data, writable: false);
        Assert.Throws<InvalidDataException>(() => Ps2ShadowPacket.Read(input, TestContext.Current.CancellationToken));
    }

    private string RetailPath(string relative)
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(path), $"Retail shadow fixture is unavailable: {relative}");
        return path;
    }

    private static uint[] ReadFirstRecord(JsonElement batches) =>
        batches[0].GetProperty("records")[0].EnumerateArray().Select(lane => lane.GetUInt32()).ToArray();

    private static async Task<string> Invoke(params string[] args)
    {
        var parse = Program.BuildRootCommand().Parse(["mesh", "shadow-packet", .. args]);
        Assert.Empty(parse.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        var result = await parse.InvokeAsync(new InvocationConfiguration { Output = output, Error = errors },
            TestContext.Current.CancellationToken);
        Assert.True(result == 0, errors.ToString());
        return output.ToString();
    }
}
