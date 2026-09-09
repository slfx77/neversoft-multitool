using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public class J2MeResourceArchiveTests
{
    [Fact]
    public void GetFileList_ListsAbsoluteOffsetsAndPreservesResourceIdsTypesAndEmptyEntries()
    {
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aN1sAAAAASUVORK5CYII=");
        byte[] midi =
        [
            .. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96,
            .. "MTrk"u8, 0, 0, 0, 4, 0, 0xFF, 0x2F, 0
        ];
        var bundle = CreateBundle((17, 0, png), (66, 3, midi), (98, 0, []), (43, 2, [2, 74, 58]));

        Assert.True(J2MeResourceArchive.IsArchive(bundle));
        var entries = J2MeResourceArchive.GetFileList(bundle);

        Assert.Equal(4, entries.Count);
        Assert.Equal("resource_017_type_00.png", entries[0].Name);
        Assert.Equal(45, entries[0].Offset);
        Assert.Equal("resource_066_type_03.mid", entries[1].Name);
        Assert.Equal(45 + png.Length, entries[1].Offset);
        Assert.Equal("resource_098_type_00.bin", entries[2].Name);
        Assert.Equal(0, entries[2].Size);
        Assert.Equal(entries[2].Offset, entries[3].Offset);
        Assert.Equal("resource_043_type_02.bin", entries[3].Name);
        Assert.All(entries, entry =>
        {
            Assert.False(entry.IsCompressed);
            Assert.Equal(entry.Size, entry.CompressedSize);
        });
    }

    [Theory]
    [InlineData("length")]
    [InlineData("count")]
    [InlineData("duplicate-id")]
    [InlineData("type")]
    [InlineData("gap")]
    [InlineData("overlap")]
    [InlineData("oversized")]
    [InlineData("trailer")]
    public void GetFileList_MalformedDirectoryRejects(string mutation)
    {
        var bundle = CreateBundle((16, 0, [1, 2]), (17, 3, [3, 4]));
        switch (mutation)
        {
            case "length": bundle[3]++; break;
            case "count": bundle[4] = 255; break;
            case "duplicate-id": bundle[15] = bundle[5]; break;
            case "type": bundle[6] = 255; break;
            case "gap": bundle[10] = 1; break;
            case "overlap": bundle[20] = 1; break;
            case "oversized": BinaryPrimitives.WriteUInt32BigEndian(bundle.AsSpan(11), uint.MaxValue); break;
            case "trailer": bundle[24] = 1; break;
        }

        Assert.False(J2MeResourceArchive.IsArchive(bundle));
        Assert.Throws<InvalidDataException>(() => J2MeResourceArchive.GetFileList(bundle));
    }

    [Fact]
    public void IsArchive_RejectsLookupTableEmptyAndTruncatedInputs()
    {
        // table.raw's length-prefixed (resource-id, bundle-number) pairs are not archive records.
        byte[] table = [0, 0, 0, 6, 177, 4, 158, 4, 157, 4];
        Assert.False(J2MeResourceArchive.IsArchive(table));
        Assert.False(J2MeResourceArchive.IsArchive([]));
        Assert.False(J2MeResourceArchive.IsArchive([0, 0, 0, 1, 0]));
        var bundle = CreateBundle((16, 0, [1, 2, 3]));
        for (var length = 0; length < bundle.Length; length++)
        {
            Assert.False(J2MeResourceArchive.IsArchive(bundle.AsSpan(0, length)));
        }
    }

    [Fact]
    public void GetFileList_TypeDoesNotInventAnExtension()
    {
        var entries = J2MeResourceArchive.GetFileList(CreateBundle(
            (1, 3, "not MIDI"u8.ToArray()), (2, 0, "PNG"u8.ToArray()),
            (3, 6, [.. "MMMD"u8, 0, 0, 0, 255])));
        Assert.All(entries, entry => Assert.EndsWith(".bin", entry.Name, StringComparison.Ordinal));
    }

    [Fact]
    public void OtaNamingRequiresTheCompleteScoreAndPreservesOffsetsAndPayload()
    {
        var tone = Convert.FromHexString("024a3a4004000d1c5a06e08350270000");
        var bundle = CreateBundle((1, 2, tone), (2, 2, tone[..^1]), (3, 0, tone), (4, 2, [2, 74, 58]));
        var entries = J2MeResourceArchive.GetFileList(bundle);
        Assert.Equal([".ott", ".bin", ".ott", ".bin"], entries.Select(item => Path.GetExtension(item.Name)));
        Assert.Equal(tone, bundle.AsSpan((int)entries[0].Offset, (int)entries[0].Size).ToArray());
        Assert.Equal(tone, bundle.AsSpan((int)entries[2].Offset, (int)entries[2].Size).ToArray());
        Assert.Equal(45, entries[0].Offset);
        Assert.Equal(45 + tone.Length, entries[1].Offset);
    }

    [Fact]
    public void ExtractFiles_WritesExactPayloadsEmptyMembersAndProgress()
    {
        var root = Path.Combine(Path.GetTempPath(), "NsMultitool_J2me_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "res2.raw");
            var output = Path.Combine(root, "output");
            File.WriteAllBytes(source, CreateBundle((16, 0, [9, 8, 7]), (17, 0, [])));
            var progress = new List<(int Done, int Total)>();

            Assert.True(J2MeResourceArchive.IsArchive(source));
            Assert.Equal(2, J2MeResourceArchive.GetFileList(source).Count);
            J2MeResourceArchive.ExtractFiles(source, output, (done, total) => progress.Add((done, total)),
                TestContext.Current.CancellationToken);

            Assert.Equal(new byte[] { 9, 8, 7 },
                File.ReadAllBytes(Path.Combine(output, "res2", "resource_016_type_00.bin")));
            Assert.Empty(File.ReadAllBytes(Path.Combine(output, "res2", "resource_017_type_00.bin")));
            Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExtractFiles_RejectsMalformedSourceBeforeCreatingOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), "NsMultitool_J2me_Invalid_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "res.raw");
            var output = Path.Combine(root, "output");
            var bundle = CreateBundle((16, 0, [1]), (17, 0, [2]));
            bundle[24] = 255;
            File.WriteAllBytes(source, bundle);
            Assert.Throws<InvalidDataException>(() => J2MeResourceArchive.ExtractFiles(source, output, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExtractFiles_CancellationPrecedesReadingSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => J2MeResourceArchive.ExtractFiles(
            "does-not-exist.raw", "unused", token: cancellation.Token));
    }

    private static byte[] CreateBundle(params (byte Id, byte Type, byte[] Data)[] resources)
    {
        var headerLength = 5 + resources.Length * 10;
        var result = new byte[headerLength + resources.Sum(resource => resource.Data.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length - 4);
        result[4] = (byte)resources.Length;
        var payloadOffset = 0;
        for (var i = 0; i < resources.Length; i++)
        {
            var resource = resources[i];
            var record = result.AsSpan(5 + i * 10, 10);
            record[0] = resource.Id;
            record[1] = resource.Type;
            BinaryPrimitives.WriteUInt32BigEndian(record[2..], (uint)payloadOffset);
            BinaryPrimitives.WriteUInt32BigEndian(record[6..], (uint)resource.Data.Length);
            resource.Data.CopyTo(result, headerLength + payloadOffset);
            payloadOffset += resource.Data.Length;
        }

        return result;
    }
}