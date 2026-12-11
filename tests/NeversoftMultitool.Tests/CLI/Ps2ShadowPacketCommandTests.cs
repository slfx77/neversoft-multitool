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
        var geometry = report.GetProperty("thawPs2InputGeometry");
        Assert.Equal("signed16DividedBy16", geometry.GetProperty("positionEncoding").GetString());
        Assert.Equal(new[] { -37.3125f, 0.125f, -4.9375f }, ReadVector(geometry, "min"));
        Assert.Equal(new[] { 37.4375f, 62.25f, 8.6875f }, ReadVector(geometry, "max"));
        var bases = geometry.GetProperty("matrixBaseQwords").EnumerateArray()
            .Select(entry => entry.GetInt32()).ToArray();
        Assert.Equal(21, bases.Length);
        Assert.Contains(28, bases);
        Assert.Equal(184, bases[^1]);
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
        var geometry = report.GetProperty("thawPs2InputGeometry");
        Assert.Equal("float32", geometry.GetProperty("positionEncoding").GetString());
        Assert.Equal(new[] { -16.875f, 0.9375f, -17.5625f }, ReadVector(geometry, "min"));
        Assert.Equal(new[] { 17.9375f, 48.4375f, 17.3125f }, ReadVector(geometry, "max"));
        Assert.False(geometry.TryGetProperty("matrixBaseQwords", out _));
    }

    [Fact]
    public async Task WidePacketReportsFiniteBoundsAndPreservesNonfiniteLanes()
    {
        var data = new byte[80];
        "SHDWPS2 TEST"u8.CopyTo(data);
        uint[] words =
        [
            1, 0x60000003, 0x00010000, 0x04000002, 0x6C028000,
            0x7FC00000, 0, 0, 0x3F800000,
            0x3F800000, 0xC0000000, 0x40400000, 0x3F800000,
            0x17000000
        ];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12 + i * sizeof(uint)), words[i]);
        }

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "synthetic.shd");
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);

        using var headers = JsonDocument.Parse(await Invoke(path));
        Assert.False(headers.RootElement.TryGetProperty("thawPs2InputGeometry", out _));
        Assert.False(headers.RootElement.GetProperty("batches")[0].TryGetProperty("records", out _));

        using var records = JsonDocument.Parse(await Invoke(path, "--records"));
        var batches = records.RootElement.GetProperty("batches");
        Assert.Equal(new uint[] { 0x7FC00000, 0, 0, 0x3F800000 }, ReadFirstRecord(batches));
        var geometry = records.RootElement.GetProperty("thawPs2InputGeometry");
        Assert.Equal(1, geometry.GetProperty("nonfinitePositionCount").GetInt32());
        Assert.Equal(new[] { 1f, -2f, 3f }, ReadVector(geometry, "min"));
        Assert.Equal(new[] { 1f, -2f, 3f }, ReadVector(geometry, "max"));

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), 0xFF800000);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        using var allNonfinite = JsonDocument.Parse(await Invoke(path, "--records"));
        var emptyGeometry = allNonfinite.RootElement.GetProperty("thawPs2InputGeometry");
        Assert.Equal(2, emptyGeometry.GetProperty("nonfinitePositionCount").GetInt32());
        Assert.False(emptyGeometry.TryGetProperty("min", out _));
        Assert.False(emptyGeometry.TryGetProperty("max", out _));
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

    private static float[] ReadVector(JsonElement geometry, string name) =>
        geometry.GetProperty(name).EnumerateArray().Select(lane => lane.GetSingle()).ToArray();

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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-shadow-packet-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
