using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3CompressionTests
{
    [Fact]
    public void LiteralFlagsAreLowBitFirstAndReloadAfterEightTokens()
    {
        byte[] source = [0, 1, 2, 3, 4, 5, 6, 7, 8, 2, 9, 0, 0, 0xCC];
        var result = GbcThps3Compression.Decompress(source, token: TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, result.Data);
        Assert.Equal(13, result.ConsumedBytes);
        Assert.Equal(9, result.LiteralCount);
        Assert.Equal(0, result.ShortCopyCount + result.LongCopyCount);
    }

    [Fact]
    public void ShortCopiesOverlapAndIncludeBothTagBoundaries()
    {
        var overlap = GbcThps3Compression.Decompress([6, 0x51, 0xFF, 0, 0], token: TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0x51, 0x51, 0x51 }, overlap.Data);
        Assert.Equal(1, overlap.ShortCopyCount);

        var source = new List<byte>();
        for (var group = 0; group < 20; group++)
        {
            source.Add(0);
            for (var item = 0; item < 8; item++)
            {
                source.Add((byte)(group * 8 + item));
            }
        }

        source.AddRange([3, 0x60, 0, 0]);
        var far = GbcThps3Compression.Decompress(source.ToArray(), token: TestContext.Current.CancellationToken);
        Assert.Equal(162, far.Data.Length);
        Assert.Equal((byte)0, far.Data[160]);
        Assert.Equal((byte)1, far.Data[161]);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(0x10, 4)]
    [InlineData(0x20, 5)]
    [InlineData(0x30, 6)]
    [InlineData(0x40, 7)]
    public void LongCopiesUseHighNibbleLengthAndForwardOverlap(int tag, int length)
    {
        var result = GbcThps3Compression.Decompress([6, 0xA5, (byte)tag, 1, 0, 0], token: TestContext.Current.CancellationToken);
        Assert.Equal(length + 1, result.Data.Length);
        Assert.All(result.Data, value => Assert.Equal((byte)0xA5, value));
        Assert.Equal(1, result.LongCopyCount);
        Assert.Equal(0, result.ExtendedCopyCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(255)]
    public void ExtendedCopiesReadAnAdditionalByteEvenWhenZero(int extension)
    {
        var result = GbcThps3Compression.Decompress([6, 0x3C, 0x50, 1, (byte)extension, 0, 0], token: TestContext.Current.CancellationToken);
        Assert.Equal(9 + extension, result.Data.Length);
        Assert.All(result.Data, value => Assert.Equal((byte)0x3C, value));
        Assert.Equal(7, result.ConsumedBytes);
        Assert.Equal(1, result.ExtendedCopyCount);
    }

    [Fact]
    public void MaximumLongDistanceUsesTheLowTagNibble()
    {
        // 4095 literals, then distance 0xFFF / length 3, then end marker.
        var source = new List<byte>();
        for (var group = 0; group < 511; group++)
        {
            source.Add(0);
            for (var item = 0; item < 8; item++)
            {
                source.Add((byte)(group * 8 + item));
            }
        }

        source.Add(0x80);
        for (var item = 0; item < 7; item++)
        {
            source.Add((byte)(4088 + item));
        }

        source.AddRange([0x0F, 0xFF, 1, 0, 0]);
        var result = GbcThps3Compression.Decompress(source.ToArray(), token: TestContext.Current.CancellationToken);
        Assert.Equal(4098, result.Data.Length);
        Assert.Equal(new byte[] { 0, 1, 2 }, result.Data[4095..]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x10)]
    [InlineData(0x50)]
    public void ZeroDistanceEndsBeforeAnyLengthExtension(int tag)
    {
        var result = GbcThps3Compression.Decompress([1, (byte)tag, 0, 0xCC], 0, TestContext.Current.CancellationToken);
        Assert.Empty(result.Data);
        Assert.Equal(3, result.ConsumedBytes);
        Assert.Equal(0, result.LongCopyCount);
    }

    [Fact]
    public void RejectsTruncationMissingHistoryAndLateDestinationOverflow()
    {
        foreach (var source in new byte[][]
                 {
                     [], [0], [1], [1, 0], [2, 0x55],
                     [2, 0x55, 0x50, 1], [1, 0xFF], [1, 0, 1]
                 })
        {
            Assert.Throws<InvalidDataException>(() => GbcThps3Compression.Decompress(source, token: TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => GbcThps3Compression.Decompress([6, 1, 0x50, 1, 255, 0, 0], 263, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3Compression.Decompress(new byte[16385], token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Compression.Decompress([1, 0, 0], 65537, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Compression.Decompress([1, 0, 0], -1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationIsCheckedBeforeDecoding()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps3Compression.Decompress([1, 0, 0], token: source.Token));
    }
}