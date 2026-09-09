using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacLvcTests(TestPaths paths)
{
    [Fact]
    public void Decompress_LiteralLengthIsOpcodeWithoutBias()
    {
        Assert.Equal(new byte[] { 10, 20, 30 }, ZodiacLvc.Decompress(Stream(3, 3, 10, 20, 30), token: TestContext.Current.CancellationToken));
        var literals = Enumerable.Range(0, 127).Select(i => (byte)i).ToArray();
        Assert.Equal(literals, ZodiacLvc.Decompress(Stream(127, [127, .. literals]), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_PatternRunCountIsBigEndianAndCountsWholePatterns()
    {
        Assert.Equal(Enumerable.Repeat((byte)0xAB, 258).ToArray(),
            ZodiacLvc.Decompress(Stream(258, 0x80, 1, 2, 0xAB), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 1, 2, 1, 2 },
            ZodiacLvc.Decompress(Stream(6, 0x81, 0, 3, 1, 2), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 },
            ZodiacLvc.Decompress(Stream(8, 0x82, 0, 2, 1, 2, 3, 4), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_16BitArithmeticHasSignedStepAndWraps()
    {
        Assert.Equal(new byte[] { 0, 0, 0xFF, 0xFF, 0xFE, 0xFF, 0xFD, 0xFF },
            ZodiacLvc.Decompress(Stream(8, 0x83, 4, 0, 0, 0xFF, 0xFF), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0, 0, 2, 0 },
            ZodiacLvc.Decompress(Stream(6, 0x83, 3, 0xFE, 0xFF, 2, 0), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_32BitArithmeticHasSigned16BitStepAndWraps()
    {
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0, 3, 0, 0, 0 },
            ZodiacLvc.Decompress(Stream(12, 0x84, 3, 0xFF, 0xFF, 0xFF, 0xFF, 2, 0), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 0, 0, 1, 0, 0, 0x80, 0, 0, 0, 0, 0, 0 },
            ZodiacLvc.Decompress(Stream(12, 0x84, 3, 0, 0, 1, 0, 0, 0x80), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_BackwardCopiesCanOverlapTheirOutput()
    {
        Assert.Equal("abcabcabcabc"u8.ToArray(),
            ZodiacLvc.Decompress(Stream(12, 3, (byte)'a', (byte)'b', (byte)'c', 0x89, 3, 0), token: TestContext.Current.CancellationToken));
        Assert.Equal("AAAAAA"u8.ToArray(), ZodiacLvc.Decompress(Stream(6, 1, (byte)'A', 0x85, 1, 0), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_ZeroLengthCommandsConsumeInputWithoutProducingOutput()
    {
        Assert.Equal(new byte[] { 0x42 }, ZodiacLvc.Decompress(Stream(1,
            0, 0x80, 0, 0, 0xAB, 0x81, 0, 0, 1, 2, 0x83, 0, 0, 0, 0, 0, 1, 0x42), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_TruncatedOperandsFailWithoutReturningPartialOutput()
    {
        byte[][] streams =
        [
            Stream(3, 3, 1, 2, 3),
            Stream(3, 0x80, 0, 3, 1),
            Stream(6, 0x81, 0, 3, 1, 2),
            Stream(8, 0x82, 0, 2, 1, 2, 3, 4),
            Stream(6, 0x83, 3, 0, 0, 1, 0),
            Stream(12, 0x84, 3, 0, 0, 0, 0, 1, 0),
            Stream(6, 1, 1, 0x85, 1, 0)
        ];
        foreach (var data in streams)
        {
            for (var length = 0; length < data.Length; length++)
            {
                Reject(data[..length]);
            }
        }
    }

    [Fact]
    public void Decompress_OutputOverrunsAndTrailingBytesAreRejected()
    {
        foreach (var data in new[]
                 {
                     Stream(2, 3, 1, 2, 3),
                     Stream(2, 0x80, 0, 3, 1),
                     Stream(5, 0x81, 0, 3, 1, 2),
                     Stream(7, 0x82, 0, 2, 1, 2, 3, 4),
                     Stream(5, 0x83, 3, 0, 0, 1, 0),
                     Stream(11, 0x84, 3, 0, 0, 0, 0, 1, 0),
                     Stream(5, 1, 1, 0x85, 1, 0),
                     Stream(1, 1, 1, 0)
                 })
        {
            Reject(data);
        }
    }

    [Fact]
    public void Decompress_ZeroOrOutOfRangeCopyDistanceIsRejected()
    {
        Reject(Stream(5, 0x85, 0, 0));
        Reject(Stream(5, 0x85, 1, 0));
        Reject(Stream(6, 1, 1, 0x85, 2, 0));
        Reject(Stream(6, 1, 1, 0x85, 0, 0));
    }

    [Fact]
    public void Decompress_RequiresType70AndNonemptyOutput()
    {
        Reject(Stream(0));
        var data = Stream(1, 1, 0x42);
        data[0] = 0x30;
        Reject(data);
        data[0] = 0x10;
        Reject(data);
    }

    [Fact]
    public void Decompress_PropagatesCancellation()
    {
        var data = Stream(1, 1, 0x42);
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => ZodiacLvc.Decompress(data, token));
        Assert.Throws<OperationCanceledException>(() => ZodiacLvc.TryDecompress(data, out _, token));
    }

    [Fact]
    public void Corpus_AllSixteenLvcMembersMatchIndependentDecodedAggregate()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variants = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(variant => variant.GetProperty("status").GetString() == "imported" &&
                              variant.GetProperty("title").GetProperty("id").GetString() == "thps4-zodiac")
            .ToArray();
        Assert.SkipWhen(variants.Length == 0, "Imported Zodiac corpus unavailable.");
        var directory = Path.Combine(root, variants[0].GetProperty("outputPath").GetString()!);
        var archivePath = Directory.GetFiles(directory, "THSL.dat", SearchOption.AllDirectories).Single();
        var archive = File.ReadAllBytes(archivePath);
        var entries = ZodiacArchive.GetFileList(archive)
            .Where(entry => entry.Name.EndsWith(".lvc", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(16, entries.Length);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long decodedLength = 0;
        foreach (var entry in entries)
        {
            var data = ZodiacLvc.Decompress(archive.AsSpan((int)entry.Offset, (int)entry.Size),
                TestContext.Current.CancellationToken);
            decodedLength += data.Length;
            digest.AppendData(data);
        }

        Assert.Equal(15149771, decodedLength);
        Assert.Equal("c70ac9ed4511d55db531b332ddb733670e128f177aff15c4e3fd01d3a62f34ef",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    private static byte[] Stream(int decodedSize, params byte[] commands)
    {
        var data = new byte[4 + commands.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, ((uint)decodedSize << 8) | 0x70u);
        commands.CopyTo(data, 4);
        return data;
    }

    private static void Reject(byte[] data)
    {
        Assert.Throws<InvalidDataException>(() => ZodiacLvc.Decompress(data));
        Assert.False(ZodiacLvc.TryDecompress(data, out var decoded));
        Assert.Empty(decoded);
    }
}