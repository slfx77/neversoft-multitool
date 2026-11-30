using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public class JamdatArchiveTests(TestPaths paths)
{
    [Theory]
    [InlineData(4096, 2)]
    [InlineData(16384, 42)]
    [InlineData(4096, 64)]
    [InlineData(4096, 8192)]
    public void JoinedStream_ParsesCountAndAbsoluteOffsets(int chunkSize, int count)
    {
        var data = BuildBundle(chunkSize, count, 3);
        Assert.True(JamdatArchive.IsArchive(data));
        var entries = JamdatArchive.GetFileList(data);
        Assert.Equal(count, entries.Count);
        Assert.Equal("member_000.bin", entries[0].Name);
        Assert.Equal(3, entries[0].Size);
        Assert.Equal(data.Length, entries[^1].Offset + entries[^1].Size);
        Assert.All(entries, entry => Assert.False(entry.IsCompressed));
    }

    [Fact]
    public void Multipart_ReadsMemberAcrossBoundaryAndExtractsExactBytes()
    {
        WithTemporaryDirectory(root =>
        {
            var data = BuildBundle(4096, 2, 6000);
            var path = WriteBundle(root, data, 4096);
            Assert.True(JamdatArchive.IsArchive(path));
            Assert.False(JamdatArchive.IsArchive(Path.Combine(root, "game.1")));
            Assert.Equal(data, JamdatArchive.ReadData(path));
            var entries = JamdatArchive.GetFileList(path);
            var expected = data.AsSpan((int)entries[0].Offset, (int)entries[0].Size).ToArray();
            Assert.Equal(expected, JamdatArchive.ReadEntry(path, entries[0]));
            var callbacks = new List<(int, int)>();
            JamdatArchive.ExtractFiles(path, Path.Combine(root, "out"),
                (done, total) => callbacks.Add((done, total)), TestContext.Current.CancellationToken);
            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(root, "out", "game", "member_000.bin")));
            Assert.Equal([(1, 2), (2, 2)], callbacks);
            entries[0].Offset++;
            Assert.Throws<InvalidDataException>(() => JamdatArchive.ReadEntry(path, entries[0]));
        });
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("extra")]
    [InlineData("alias")]
    public void Multipart_RejectsIncompleteOrAmbiguousCompanionsBeforeWriting(string defect)
    {
        WithTemporaryDirectory(root =>
        {
            var data = BuildBundle(4096, 2, 6000);
            var path = WriteBundle(root, data, 4096);
            var second = Path.Combine(root, "game.1");
            switch (defect)
            {
                case "missing": File.Delete(second); break;
                case "short": File.WriteAllBytes(second, new byte[4095]); break;
                case "long": File.WriteAllBytes(second, new byte[4097]); break;
                case "extra": File.WriteAllBytes(Path.Combine(root, "game.3"), [0]); break;
                case "alias": File.Copy(second, Path.Combine(root, "game.01")); break;
            }

            Assert.False(JamdatArchive.IsArchive(path));
            Assert.Throws<InvalidDataException>(() => JamdatArchive.ReadData(path));
            var output = Path.Combine(root, "out");
            Assert.Throws<InvalidDataException>(() => JamdatArchive.ExtractFiles(path, output, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
        });
    }

    [Theory]
    [InlineData("size")]
    [InlineData("chunk")]
    [InlineData("count-zero")]
    [InlineData("count-negative")]
    [InlineData("count-unbounded")]
    [InlineData("offset-table")]
    [InlineData("offset-order")]
    [InlineData("offset-end")]
    public void JoinedStream_RejectsMalformedDirectory(string defect)
    {
        var data = BuildBundle(4096, 2, 100);
        switch (defect)
        {
            case "size": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length - 1); break;
            case "chunk": BinaryPrimitives.WriteInt32BigEndian(data, 1024); break;
            case "count-zero": data[8] = 0; break;
            case "count-negative": data[8] = 0xFE; break;
            case "count-unbounded": data[8] = data[9] = data[10] = 0xFF; break;
            case "offset-table": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(9), 16); break;
            case "offset-order": data.AsSpan(9, 4).CopyTo(data.AsSpan(13)); break;
            case "offset-end": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(13), data.Length); break;
        }

        Assert.False(JamdatArchive.IsArchive(data));
        Assert.Throws<InvalidDataException>(() => JamdatArchive.GetFileList(data));
    }

    [Fact]
    public void JoinedStream_RejectsTruncationAtEveryHeaderByte()
    {
        var data = BuildBundle(4096, 2, 100);
        for (var size = 0; size <= 17; size++)
        {
            var truncated = data[..size];
            Assert.False(JamdatArchive.IsArchive(truncated));
            Assert.Throws<InvalidDataException>(() => JamdatArchive.GetFileList(truncated));
        }
    }

    [CorpusFact]
    public void ImportedThawCorpus_ContainsTwoValidatedBundleFamilies()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds unavailable.");
        var catalogPath = Path.Combine(paths.SampleBuildsDir!, "mobile-catalog.json");
        Assert.SkipWhen(!File.Exists(catalogPath), "Mobile catalog unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(catalogPath));
        var families = new Dictionary<string, (int Copies, int Members, int Length)>();
        foreach (var variant in catalog.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.GetProperty("status").GetString() != "imported" ||
                variant.GetProperty("title").ValueKind == JsonValueKind.Null ||
                variant.GetProperty("title").GetProperty("id").GetString() != "thaw-j2me")
            {
                continue;
            }

            var directory = Path.Combine(paths.SampleBuildsDir!, variant.GetProperty("outputPath").GetString()!);
            var path = Path.Combine(directory, "Contents", "game.0");
            var data = JamdatArchive.ReadData(path);
            var entries = JamdatArchive.GetFileList(data);
            using var jar = ArchiveFileSystem.TryOpen(MobileCorpus.PackageIn(directory));
            Assert.NotNull(jar);
            using var nested = jar.TryOpenNested(Assert.IsType<ArchiveEntry>(jar.FindByPath("game.0")),
                TestContext.Current.CancellationToken);
            Assert.NotNull(nested);
            Assert.Equal(entries.Select(entry => entry.Name), nested.Entries.Select(entry => entry.Name));
            foreach (var entry in nested.Entries)
                Assert.Equal(data.AsSpan((int)entry.Offset, (int)entry.Size).ToArray(), nested.ReadEntry(entry));
            var hash = Convert.ToHexStringLower(SHA256.HashData(data));
            families.TryGetValue(hash, out var prior);
            families[hash] = (prior.Copies + 1, entries.Count, data.Length);
        }

        Assert.Equal(2, families.Count);
        // The curated media corpus excludes four packages present in the historical import.
        var curatedLayout = catalog.RootElement.TryGetProperty("layout", out var layout) &&
                            layout.GetString()?.Contains("../Media/<outputPath>/", StringComparison.Ordinal) == true;
        Assert.Equal((curatedLayout ? 2 : 5, 42, 234507),
            families["6e1515b3d0f5ec7b645d1de322e15179af3d310de1abbdd5212015753ce33a06"]);
        Assert.Equal((curatedLayout ? 5 : 6, 41, 251236),
            families["aa46363e9299e6e536ff1d3c5c3e0e7f635e577788ed2f5f5c2f5d684426897b"]);
    }

    private static byte[] BuildBundle(int chunkSize, int count, int memberSize)
    {
        var encoded = new List<byte>();
        var remaining = count;
        do
        {
            var payload = remaining & 0x7F;
            remaining >>= 7;
            var more = remaining != 0 || (payload & 0x40) != 0;
            encoded.Add((byte)((payload << 1) | (more ? 1 : 0)));
            if (!more)
            {
                break;
            }
        } while (true);

        var headerLength = 8 + encoded.Count + count * 4;
        var data = new byte[headerLength + count * memberSize];
        BinaryPrimitives.WriteInt32BigEndian(data, chunkSize);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        encoded.ToArray().CopyTo(data, 8);
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8 + encoded.Count + i * 4), headerLength + i * memberSize);
            data.AsSpan(headerLength + i * memberSize, memberSize).Fill((byte)(i + 1));
        }

        return data;
    }

    private static string WriteBundle(string root, byte[] data, int chunkSize)
    {
        for (var offset = 0; offset < data.Length; offset += chunkSize)
        {
            File.WriteAllBytes(Path.Combine(root, $"game.{offset / chunkSize}"),
                data.AsSpan(offset, Math.Min(chunkSize, data.Length - offset)).ToArray());
        }

        return Path.Combine(root, "game.0");
    }

    private static void WithTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "Neversoft_Jamdat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
