using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks the borrowed exact-size decoder independently of archive publication.</summary>
public sealed class LzssStreamDecoderTests
{
    /// <summary>Logical consumption excludes both buffered trailing bytes and short-read chunk boundaries.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(65536)]
    public void LiteralsRetainLogicalConsumptionAndBorrowedStreams(int chunkSize)
    {
        byte[] encoded = [0xFF, 0x48, 0x65, 0x6C, 0x6C, 0x6F, 0x21, 0x21, 0x21, 0xDE, 0xAD];
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: chunkSize);
        using var bytes = new MemoryStream();
        using var output = new LzssStreamProbe(bytes);

        var consumed = LzssDecoder.DecodeTo(input, output, 8);
        var spanResult = LzssDecoder.Decode(encoded, 8, out var spanConsumed);

        Assert.Equal(9L, consumed);
        Assert.Equal(9, spanConsumed);
        Assert.Equal("Hello!!!"u8.ToArray(), bytes.ToArray());
        Assert.Equal(spanResult, bytes.ToArray());
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
        if (chunkSize == 65536)
        {
            Assert.Equal(encoded.Length, input.Position);
            Assert.True(input.Position > consumed);
        }
    }

    /// <summary>A match can overlap its own writes, wrap the ring and stop at the declared target.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(19)]
    public void OverlappingMatchStopsAtTarget(int target)
    {
        // Literal A enters ring slot 0xFEE; the following 18-byte match reads its own writes.
        byte[] encoded = [0x01, 0x41, 0xEE, 0xFF, 0xFA, 0xFB];
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 1);
        using var output = new MemoryStream();

        Assert.Equal(4L, LzssDecoder.DecodeTo(input, output, target));
        Assert.Equal(Enumerable.Repeat((byte)'A', target).ToArray(), output.ToArray());
        Assert.Equal(output.ToArray(), LzssDecoder.Decode(encoded, target, out var consumed));
        Assert.Equal(4, consumed);
    }

    /// <summary>A back-reference crossing ring offset 4095 retains the established history ordering.</summary>
    [Fact]
    public void MatchReadsAcrossTheRingBoundary()
    {
        var prefix = Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray();
        byte[] encoded = [.. EncodeLiterals(prefix), 0x00, 0xFA, 0xFF];
        byte[] expected = [.. prefix, .. prefix.AsSpan(12, 18).ToArray()];
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 7);
        using var output = new MemoryStream();

        Assert.Equal(encoded.LongLength, LzssDecoder.DecodeTo(input, output, expected.Length));
        Assert.Equal(expected, output.ToArray());
        Assert.Equal(expected, LzssDecoder.Decode(encoded, expected.Length, out var consumed));
        Assert.Equal(encoded.Length, consumed);
    }

    /// <summary>The initially untouched ring contains spaces followed by the original eighteen zero bytes.</summary>
    [Fact]
    public void InitialRingKeepsSpaceAndZeroRegions()
    {
        byte[] encoded = [0x00, 0x00, 0x00, 0xEE, 0xF0];
        byte[] expected = [0x20, 0x20, 0x20, 0x20, 0x20, 0x20];
        // The first match writes three spaces into 0xFEE; the next match must observe those writes.
        using var input = new MemoryStream(encoded, false);
        using var output = new MemoryStream();
        Assert.Equal(5L, LzssDecoder.DecodeTo(input, output, expected.Length));
        Assert.Equal(expected, output.ToArray());

        byte[] zeroMatch = [0x00, 0xEE, 0xF0];
        using var zeroInput = new MemoryStream(zeroMatch, false);
        using var zeroOutput = new MemoryStream();
        Assert.Equal(3L, LzssDecoder.DecodeTo(zeroInput, zeroOutput, 3));
        Assert.Equal(new byte[3], zeroOutput.ToArray());
    }

    /// <summary>Stopping within a flag group consumes only the literals needed for the target.</summary>
    [Fact]
    public void PartialFlagGroupLeavesLogicalTrailingInput()
    {
        byte[] encoded = [0xFF, 0x41, 0x42, 0x43, 0x44, 0x45];
        using var input = new MemoryStream(encoded, false);
        using var output = new MemoryStream();

        Assert.Equal(4L, LzssDecoder.DecodeTo(input, output, 3));
        Assert.Equal("ABC"u8.ToArray(), output.ToArray());
    }

    /// <summary>A zero-size payload does not inspect encoded bytes or touch the output cursor.</summary>
    [Fact]
    public void ZeroTargetDoesNotReadOrWrite()
    {
        using var input = new LzssStreamProbe(new MemoryStream([0xFF], false));
        using var output = new LzssStreamProbe(new MemoryStream());

        Assert.Equal(0L, LzssDecoder.DecodeTo(input, output, 0));
        Assert.Equal(0, input.ReadCalls);
        Assert.Equal(0, output.WriteCalls);
        Assert.Equal(0, input.Position);
        Assert.Equal(0, output.Position);
    }

    /// <summary>Partial flags, literals and match pairs preserve the exact established truncation message.</summary>
    [Theory]
    [InlineData(new byte[] { }, 1, 0)]
    [InlineData(new byte[] { 0xFF }, 1, 0)]
    [InlineData(new byte[] { 0xFF, 0x41 }, 2, 1)]
    [InlineData(new byte[] { 0x00, 0x00 }, 3, 0)]
    public void TruncatedTokensRetainTheExactFailure(byte[] encoded, int target, int produced)
    {
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 1);
        using var output = new LzssStreamProbe(new MemoryStream());

        var failure = Assert.Throws<InvalidDataException>(() => LzssDecoder.DecodeTo(input, output, target));
        var originalFailure = Assert.Throws<InvalidDataException>(() => LzssDecoder.Decode(encoded, target));

        Assert.Equal($"LZSS stream ended after {produced} of {target} decompressed bytes.", failure.Message);
        Assert.Equal(originalFailure.Message, failure.Message);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>An output failure is propagated unchanged after a bounded prefix, without closing either stream.</summary>
    [Fact]
    public void OutputFailurePreservesExceptionAndBorrowedOwnership()
    {
        var expected = Enumerable.Repeat((byte)0x4B, 65537).ToArray();
        using var input = new LzssStreamProbe(new MemoryStream(EncodeLiterals(expected), false));
        using var bytes = new MemoryStream();
        var expectedFailure = new IOException("injected LZSS destination failure");
        using var output = new LzssStreamProbe(bytes, writeFailure: expectedFailure, failureWriteCall: 2);

        var failure = Assert.Throws<IOException>(() => LzssDecoder.DecodeTo(input, output, expected.Length));

        Assert.Same(expectedFailure, failure);
        Assert.Equal(65536, bytes.Length);
        Assert.Equal(expected.AsSpan(0, 65536).ToArray(), bytes.ToArray());
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>A multi-megabyte payload crosses many bounded buffers with exact decoded bytes and consumption.</summary>
    [Fact]
    public void LargePayloadUsesBoundedReadAndWriteRequests()
    {
        var expected = Enumerable.Range(0, 2 * 1024 * 1024 + 7).Select(index => (byte)(index % 251)).ToArray();
        var encoded = EncodeLiterals(expected);
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 8191);
        using var bytes = new MemoryStream();
        using var output = new LzssStreamProbe(bytes);

        Assert.Equal(encoded.LongLength, LzssDecoder.DecodeTo(input, output, expected.Length));

        Assert.Equal(expected, bytes.ToArray());
        Assert.Equal(65536, input.MaximumReadRequest);
        Assert.Equal(65536, output.MaximumWriteRequest);
        Assert.True(input.ReadCalls > 100);
        Assert.True(output.WriteCalls > 30);
    }

    /// <summary>Authors literal-only groups independently of production encoding or decoding code.</summary>
    /// <param name="bytes">The exact decoded fixture bytes.</param>
    /// <returns>One flag byte for each group of at most eight literal bytes.</returns>
    private static byte[] EncodeLiterals(ReadOnlySpan<byte> bytes)
    {
        using var encoded = new MemoryStream();
        for (var position = 0; position < bytes.Length; position += 8)
        {
            encoded.WriteByte(0xFF);
            encoded.Write(bytes.Slice(position, Math.Min(8, bytes.Length - position)));
        }
        return encoded.ToArray();
    }
}
