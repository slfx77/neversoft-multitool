using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

public sealed class InfospaceImageBankTests(TestPaths paths)
{
    [Fact]
    public void TwoColorRuns_UseHighNibbleOneLowNibbleZeroAndIndexZeroTransparency()
    {
        var image = InfospaceImageBank.DecodeImage(Body(4, 1, [255, 0, 255, 255, 0, 255], [0x22]));
        Assert.Equal(new byte[]
        {
            255, 0, 255, 255, 255, 0, 255, 255,
            255, 0, 255, 0, 255, 0, 255, 0
        }, image.Pixels);
        Assert.True(image.TransparentIndexZero);
    }

    [Fact]
    public void PackedIndices_AreLeastSignificantFirstAndCrossRowsWithoutPadding()
    {
        var image = InfospaceImageBank.DecodeImage(Body(3, 2, Palette(4), [1, 0xE4, 0x01]));
        Assert.Equal(new byte[] { 0, 1, 2, 3, 1, 0 }, RedChannels(image));
        Assert.Equal("packed-lsb-2", image.Encoding);
    }

    [Theory]
    [InlineData(3, 0x41, 1, 2, "indexed-rle-2")]
    [InlineData(5, 0x22, 2, 3, "indexed-rle-4")]
    public void IndexedRle_PartitionsColorAndCountBits(int colors, byte packed, byte index, int count, string encoding)
    {
        var image = InfospaceImageBank.DecodeImage(Body(count, 1, Palette(colors), [0, packed]));
        Assert.All(RedChannels(image), value => Assert.Equal(index, value));
        Assert.Equal(encoding, image.Encoding);
    }

    [Fact]
    public void EightBitRle_UsesUnsignedIndexAndCountPlusOne()
    {
        var image = InfospaceImageBank.DecodeImage(Body(256, 1, Palette(256), [0, 200, 255]));
        Assert.All(RedChannels(image), value => Assert.Equal(200, value));
        Assert.Equal("indexed-rle-8", image.Encoding);
    }

    [Fact]
    public void Bank_RejectsOverrunBadIndexTruncationTrailingDataAndEmptyInput()
    {
        Assert.Throws<InvalidDataException>(() => InfospaceImageBank.Read([]));
        Assert.Throws<InvalidDataException>(() => InfospaceImageBank.DecodeImage(Body(1, 1, Palette(2), [0x20])));
        Assert.Throws<InvalidDataException>(() => InfospaceImageBank.DecodeImage(Body(1, 1, Palette(3), [1, 3])));
        var bank = Bank(Body(2, 1, Palette(2), [0x11]));
        Assert.False(InfospaceImageBank.Parse(bank[..^1]).Success);
        Assert.False(InfospaceImageBank.Parse([.. bank, 0]).Success);
        Assert.Throws<InvalidDataException>(() => InfospaceImageBank.DecodeImage(Body(1, 1, Palette(2), [0x10, 0])));
    }

    [Fact]
    public void Bank_PreservesPhysicalOffsetsAndEncodedLengths()
    {
        var first = Body(1, 1, Palette(2), [0x10]);
        var second = Body(1, 1, Palette(3), [1, 2]);
        var records = InfospaceImageBank.Read(Bank(first, second));
        Assert.Equal(2, records.Count);
        Assert.Equal((0, first.Length), (records[0].Offset, records[0].EncodedLength));
        Assert.Equal((first.Length + 2, second.Length), (records[1].Offset, records[1].EncodedLength));
    }

    [Fact]
    public void Bank_RecordCountLimitBoundsSmallImageObjectOverhead()
    {
        var image = Body(1, 1, Palette(2), [0x10]);
        Assert.Equal(4096, InfospaceImageBank.Read(Bank(Enumerable.Repeat(image, 4096).ToArray())).Count);
        Assert.Throws<InvalidDataException>(() =>
            InfospaceImageBank.Read(Bank(Enumerable.Repeat(image, 4097).ToArray())));
    }

    [Fact]
    public void Manifest_PreservesEscapedSourceAndExactHashesWithoutSerializerMetadata()
    {
        const string source = "variant \\\"α\\\"\\n::resource_096_type_00.bin";
        var bytes = Bank(Body(2, 1, [255, 0, 255, 0, 255, 0], [0x11]));
        var records = InfospaceImageBank.Read(bytes);
        using var manifest = JsonDocument.Parse(InfospaceImageBank.CreateManifest(source, bytes, records));
        var root = manifest.RootElement;
        Assert.Equal(source, root.GetProperty("source").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), root.GetProperty("sourceSha256").GetString());
        var image = Assert.Single(root.GetProperty("images").EnumerateArray());
        Assert.Equal(0, image.GetProperty("index").GetInt32());
        Assert.Equal(records[0].FileName(0), image.GetProperty("file").GetString());
        Assert.Equal(2, image.GetProperty("width").GetInt32());
        Assert.Equal(1, image.GetProperty("height").GetInt32());
        Assert.Equal(2, image.GetProperty("paletteColors").GetInt32());
        Assert.Equal("two-color-nibble-runs", image.GetProperty("encoding").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(records[0].Pixels)),
            image.GetProperty("rgbaSha256").GetString());
    }

    [Theory]
    [InlineData("resource_096_type_00.bin", true)]
    [InlineData("resource_255_type_00.BIN", true)]
    [InlineData("resource_096_type_03.bin", false)]
    [InlineData("resource_256_type_00.bin", false)]
    [InlineData("resource_+01_type_00.bin", false)]
    [InlineData("scene.bin", false)]
    [InlineData("resource_096_type_00.bin.ps2", false)]
    public void CandidateNames_StayWithinSynthesizedJ2meTypeZeroResources(string name, bool expected)
    {
        Assert.Equal(expected, InfospaceImageBank.IsCandidateFileName(name));
    }

    [Fact]
    public void ImportedP8Pg_All861Banks12427ImagesMatchIndependentDecoderHashes()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var banks = 0;
        var packages = 0;
        foreach (var variant in catalog.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.GetProperty("status").GetString() != "imported" ||
                variant.GetProperty("title").GetProperty("id").GetString() is not ("thp8-j2me" or "thpg-j2me"))
            {
                continue;
            }

            var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
            var packageId = Path.GetFileName(directory);
            using var jar = ArchiveFileSystem.TryOpen(Path.Combine(directory, "original.jar"));
            Assert.NotNull(jar);
            var packageBanks = 0;
            foreach (var entry in jar.Entries)
            {
                using var nested = jar.TryOpenNested(entry);
                if (nested?.Type != ArchiveAssetType.J2meResource)
                {
                    continue;
                }

                foreach (var resource in
                         nested.Entries.Where(item => InfospaceImageBank.IsCandidateFileName(item.Name)))
                {
                    IReadOnlyList<InfospaceImageBank.ImageRecord> records;
                    try
                    {
                        records = InfospaceImageBank.Read(nested.ReadEntry(resource));
                    }
                    catch (InvalidDataException)
                    {
                        continue;
                    }

                    banks++;
                    packageBanks++;
                    foreach (var image in records)
                    {
                        var key = $"{packageId}/{entry.FullName}/{resource.Name.Substring(9, 3)}/{image.Offset:D6}";
                        hashes.Add(key, Convert.ToHexStringLower(SHA256.HashData(image.Pixels)));
                    }
                }
            }

            Assert.True(packageBanks > 0, directory);
            packages++;
        }

        Assert.Equal(164, packages);
        Assert.Equal(861, banks);
        Assert.Equal(12427, hashes.Count);
        var manifest = string.Join('\n', hashes.Select(pair => pair.Key + "\t" + pair.Value));
        Assert.Equal("6bc4363bb16cc67d70f66ab4b53eb8ddba3115a212f3260887d0216ab22b0093",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))));
    }

    internal static byte[] Body(int width, int height, byte[] palette, byte[] pixels)
    {
        var bytes = new byte[5 + palette.Length + pixels.Length];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)height);
        bytes[4] = (byte)(palette.Length / 3 - 1);
        palette.CopyTo(bytes, 5);
        pixels.CopyTo(bytes, 5 + palette.Length);
        return bytes;
    }

    internal static byte[] Bank(params byte[][] images)
    {
        using var stream = new MemoryStream();
        foreach (var image in images)
        {
            stream.WriteByte((byte)(image.Length >> 8));
            stream.WriteByte((byte)image.Length);
            stream.Write(image);
        }

        return stream.ToArray();
    }

    private static byte[] Palette(int colors)
    {
        var palette = new byte[colors * 3];
        for (var color = 0; color < colors; color++)
        {
            palette[color * 3] = (byte)color;
        }

        return palette;
    }

    private static byte[] RedChannels(InfospaceImageBank.ImageRecord image)
    {
        return Enumerable.Range(0, image.Width * image.Height).Select(index => image.Pixels[index * 4]).ToArray();
    }
}