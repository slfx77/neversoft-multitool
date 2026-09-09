using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2CompressionTests(TestPaths paths)
{
    [Fact]
    public void StoredDescriptorSelectionsMatchIndependentNativeControlReference()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null || paths.GoldenFilesDir == null, "GBC fixture or goldens unavailable");
        var rom = File.ReadAllBytes(path);
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Compression.json")));
        Assert.Equal(golden.RootElement.GetProperty("romSha256").GetString(),
            Convert.ToHexStringLower(SHA256.HashData(rom)));
        var records = golden.RootElement.GetProperty("records");
        Assert.Equal(17, records.GetArrayLength());
        foreach (var record in records.EnumerateArray())
        {
            var offset = record.GetProperty("sourceOffset").GetInt32();
            var remainingBankBytes = 0x4000 - offset % 0x4000;
            var result = GbcThps2Compression.Decompress(rom.AsSpan(offset, remainingBankBytes), record.GetProperty("requestedBytes").GetInt32(), TestContext.Current.CancellationToken);
            Assert.Equal(record.GetProperty("consumedBytes").GetInt32(), result.ConsumedBytes);
            Assert.Equal(record.GetProperty("headerValue").GetUInt16(), result.HeaderValue);
            Assert.Equal(record.GetProperty("decodedBytes").GetInt32(), result.Data.Length);
            Assert.Equal(record.GetProperty("decodedSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(result.Data)));
        }
        // Entries 1/2 are deliberately included as literal decoder selections,
        // this does not classify their unproven native targets as authored art.
    }

    [Fact]
    public void LiteralAndOverlappingRingCopyPreserveHeaderAndCarrierTail()
    {
        byte[] source = [4, 0, 1, 65, 0xEE, 0x74, 0xFF, 0xFF];
        var result = GbcThps2Compression.Decompress(source, 8, TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Repeat((byte)65, 8), result.Data);
        Assert.Equal(6, result.ConsumedBytes);
        Assert.Equal((ushort)4, result.HeaderValue);
        Assert.Equal(1, result.LiteralCount);
        Assert.Equal(1, result.CopyCount);
        Assert.Equal(0, result.FinalTokenExtraBytes);
    }

    [Fact]
    public void HistoryBitElevenIsMaskedByNativeRingAddressing()
    {
        var lower = GbcThps2Compression.Decompress([0, 0, 1, 65, 0xEE, 0x74], 8, TestContext.Current.CancellationToken);
        var upper = GbcThps2Compression.Decompress([0, 0, 1, 65, 0xEE, 0xF4], 8, TestContext.Current.CancellationToken);
        Assert.Equal(lower.Data, upper.Data);
    }

    [Fact]
    public void InitialHistoryIsZeroAndFinalCopyCompletesPastRequestedEnd()
    {
        var result = GbcThps2Compression.Decompress([0xFF, 0xFF, 0, 0, 15], 1, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[18], result.Data);
        Assert.Equal(17, result.FinalTokenExtraBytes);
        Assert.Equal(5, result.ConsumedBytes);
        Assert.Equal((ushort)65535, result.HeaderValue);
    }

    [Fact]
    public void FlagsReloadAfterEightLowBitFirstLiterals()
    {
        var result = GbcThps2Compression.Decompress([12, 0, 255, 1, 2, 3, 4, 5, 6, 7, 8, 1, 9], 9, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, result.Data);
        Assert.Equal(9, result.LiteralCount);
        Assert.Equal(0, result.CopyCount);
    }

    [Fact]
    public void TruncatedSourceAndUnboundedRequestsFail()
    {
        Assert.Throws<InvalidDataException>(() => GbcThps2Compression.Decompress([], 1, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps2Compression.Decompress([0, 0, 1], 1, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps2Compression.Decompress([0, 0, 0, 0], 1, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps2Compression.Decompress(new byte[16385], 1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps2Compression.Decompress([0, 0], 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps2Compression.Decompress([0, 0], 4081, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationPrecedesSourceWork()
    {
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps2Compression.Decompress([0, 0, 1, 1], 1, new CancellationToken(true)));
    }
}