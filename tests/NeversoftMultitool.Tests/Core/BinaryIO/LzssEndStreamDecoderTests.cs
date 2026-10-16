using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks bounded headerless decoding against explicit legacy tails, ring behavior and borrowed I/O.</summary>
public sealed class LzssEndStreamDecoderTests
{
    /// <summary>Incomplete headerless tokens return only their established decoded prefix and consume EOF.</summary>
    [Theory]
    [InlineData(new byte[] { }, new byte[] { })]
    [InlineData(new byte[] { 0xFF }, new byte[] { })]
    [InlineData(new byte[] { 0x00 }, new byte[] { })]
    [InlineData(new byte[] { 0x00, 0xEE }, new byte[] { })]
    [InlineData(new byte[] { 0xFF, 0x41 }, new byte[] { 0x41 })]
    [InlineData(new byte[] { 0x01, 0x41, 0xEE }, new byte[] { 0x41 })]
    [InlineData(new byte[] { 0xFF, 1, 2, 3, 4, 5, 6, 7, 8, 0xFF }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
    [InlineData(new byte[] { 0xFF, 1, 2, 3, 4, 5, 6, 7, 8, 0x00, 0xEE }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
    public void PartialFinalTokensPreserveTheLegacyPrefix(byte[] encoded, byte[] expected)
    {
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 1);
        using var bytes = new MemoryStream();
        using var output = new LzssStreamProbe(bytes);

        var written = LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken);

        Assert.Equal(expected.LongLength, written);
        Assert.Equal(expected, bytes.ToArray());
        Assert.Equal(expected, LzssDecoder.DecodeToEnd(encoded));
        Assert.Equal(encoded.LongLength, input.Position);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>A full match reads its own writes instead of copying a stale eighteen-byte history slice.</summary>
    [Fact]
    public void OverlappingMatchRetainsAllEighteenBytes()
    {
        byte[] encoded = [0x01, 0x41, 0xEE, 0xFF];
        var expected = Enumerable.Repeat((byte)'A', 19).ToArray();
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 1);
        using var output = new MemoryStream();

        Assert.Equal(19L, LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken));
        Assert.Equal(expected, output.ToArray());
        Assert.Equal(expected, LzssDecoder.DecodeToEnd(encoded));
    }

    /// <summary>A back-reference crossing slot 4095 retains the same history ordering after a complete ring wrap.</summary>
    [Fact]
    public void MatchReadsAcrossTheRingBoundary()
    {
        var prefix = Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray();
        byte[] encoded = [.. EncodeLiterals(prefix), 0x00, 0xFA, 0xFF];
        byte[] expected = [.. prefix, .. prefix.AsSpan(12, 18).ToArray()];
        using var input = new LzssStreamProbe(new MemoryStream(encoded, false), readChunk: 7);
        using var output = new MemoryStream();

        Assert.Equal(expected.LongLength,
            LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken));
        Assert.Equal(expected, output.ToArray());
        Assert.Equal(expected, LzssDecoder.DecodeToEnd(encoded));
    }

    /// <summary>Short reads and repeated output-buffer boundaries retain exact bytes without seeking or flushing.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8191)]
    [InlineData(65536)]
    public void LiteralPayloadCrossesBoundedBuffersWithoutOwningStreams(int readChunk)
    {
        var expected = Enumerable.Range(0, 2 * 65536 + 7).Select(index => (byte)(index % 251)).ToArray();
        var encoded = EncodeLiterals(expected);
        using var inputCursor = new NonSeekingCallbackStream(new MemoryStream(encoded, false));
        using var input = new LzssStreamProbe(inputCursor, readChunk: readChunk);
        using var bytes = new MemoryStream();
        using var outputCursor = new NonSeekingCallbackStream(bytes);
        using var output = new LzssStreamProbe(outputCursor);

        Assert.Equal(expected.LongLength,
            LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken));

        Assert.Equal(expected, bytes.ToArray());
        Assert.Equal(65536, input.MaximumReadRequest);
        Assert.Equal(65536, output.MaximumWriteRequest);
        Assert.Equal(3, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
        Assert.False(inputCursor.IsDisposed);
        Assert.False(outputCursor.IsDisposed);
    }

    /// <summary>Decoded output size does not cause corresponding decoder allocations.</summary>
    [Fact]
    public void LargerPayloadAllocatesOnlyFixedDecoderBuffers()
    {
        using var warmup = new MemoryStream([0xFF, 0x41], false);
        LzssDecoder.DecodeToEnd(warmup, Stream.Null, TestContext.Current.CancellationToken);
        var expected = Enumerable.Range(0, 8 * 65536 + 7).Select(index => (byte)(index % 251)).ToArray();
        using var input = new LzssStreamProbe(new MemoryStream(EncodeLiterals(expected), false));
        using var output = new LzssStreamProbe(Stream.Null);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var written = LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expected.LongLength, written);
        Assert.InRange(allocated, 0L, 180L * 1024);
        Assert.Equal(65536, input.MaximumReadRequest);
        Assert.Equal(65536, output.MaximumWriteRequest);
        Assert.Equal(9, output.WriteCalls);
    }

    /// <summary>An already-canceled request touches neither borrowed stream and preserves token identity.</summary>
    [Fact]
    public void InitialCancellationPreventsAllIo()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var input = new LzssStreamProbe(new MemoryStream([0xFF, 0x41], false));
        using var output = new LzssStreamProbe(new MemoryStream());

        var failure = Assert.Throws<OperationCanceledException>(() =>
            LzssDecoder.DecodeToEnd(input, output, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, input.ReadCalls);
        Assert.Equal(0, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>Cancellation raised by a completed read is observed before any decoded output is written.</summary>
    [Fact]
    public void CancellationAfterInputReadPreservesTheToken()
    {
        using var cancellation = new CancellationTokenSource();
        using var inputCursor = new NonSeekingCallbackStream(new MemoryStream([0xFF, 0x41], false),
            afterRead: _ => cancellation.Cancel());
        using var input = new LzssStreamProbe(inputCursor);
        using var output = new LzssStreamProbe(new MemoryStream());

        var failure = Assert.Throws<OperationCanceledException>(() =>
            LzssDecoder.DecodeToEnd(input, output, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, input.ReadCalls);
        Assert.Equal(0, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>Cancellation during the final EOF read cannot become successful permissive truncation.</summary>
    [Fact]
    public void CancellationAtEofCannotReturnAResult()
    {
        using var cancellation = new CancellationTokenSource();
        using var inputCursor = new NonSeekingCallbackStream(new MemoryStream([0xFF, 0x41], false),
            afterRead: count =>
            {
                if (count == 0)
                {
                    cancellation.Cancel();
                }
            });
        using var output = new LzssStreamProbe(new MemoryStream());

        var failure = Assert.Throws<OperationCanceledException>(() =>
            LzssDecoder.DecodeToEnd(inputCursor, output, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, output.WriteCalls);
        Assert.False(inputCursor.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>Cancellation immediately after a bounded write stops with that prefix and leaves streams open.</summary>
    [Fact]
    public void CancellationAfterOutputWritePreservesTheBoundedPrefix()
    {
        using var cancellation = new CancellationTokenSource();
        var expected = Enumerable.Repeat((byte)'K', 65537).ToArray();
        using var input = new LzssStreamProbe(new MemoryStream(EncodeLiterals(expected), false));
        using var bytes = new MemoryStream();
        using var outputCursor = new NonSeekingCallbackStream(bytes, afterWrite: cancellation.Cancel);
        using var output = new LzssStreamProbe(outputCursor);

        var failure = Assert.Throws<OperationCanceledException>(() =>
            LzssDecoder.DecodeToEnd(input, output, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(65536L, bytes.Length);
        Assert.Equal(1, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
        Assert.False(outputCursor.IsDisposed);
    }

    /// <summary>Input access failures retain their original exception rather than becoming ordinary EOF.</summary>
    [Fact]
    public void InputFailureIsNotTreatedAsAPartialToken()
    {
        var expectedFailure = new IOException("injected headerless LZSS input failure");
        using var inputCursor = new NonSeekingCallbackStream(new MemoryStream([0xFF, 0x41], false),
            afterRead: _ => throw expectedFailure);
        using var input = new LzssStreamProbe(inputCursor);
        using var output = new LzssStreamProbe(new MemoryStream());

        var failure = Assert.Throws<IOException>(() =>
            LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken));

        Assert.Same(expectedFailure, failure);
        Assert.Equal(0, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>A destination error after one complete output chunk preserves its exact exception and prefix.</summary>
    [Fact]
    public void OutputFailurePreservesExceptionAndBorrowedOwnership()
    {
        var expected = Enumerable.Repeat((byte)'K', 65537).ToArray();
        using var input = new LzssStreamProbe(new MemoryStream(EncodeLiterals(expected), false));
        using var bytes = new MemoryStream();
        var expectedFailure = new IOException("injected headerless LZSS output failure");
        using var output = new LzssStreamProbe(bytes, writeFailure: expectedFailure, failureWriteCall: 2);

        var failure = Assert.Throws<IOException>(() =>
            LzssDecoder.DecodeToEnd(input, output, TestContext.Current.CancellationToken));

        Assert.Same(expectedFailure, failure);
        Assert.Equal(65536L, bytes.Length);
        Assert.Equal(expected.AsSpan(0, 65536).ToArray(), bytes.ToArray());
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>Invalid borrowed streams are rejected before decoding or disposing caller storage.</summary>
    [Fact]
    public void InvalidInputsAreRejectedWithoutTakingOwnership()
    {
        using var input = new LzssStreamProbe(new MemoryStream([0xFF, 0x41], false));
        using var output = new LzssStreamProbe(new MemoryStream());
        using var readOnlyOutput = new MemoryStream([0x00], false);
        using var unreadableInput = new MemoryStream();
        unreadableInput.Dispose();

        Assert.Throws<ArgumentNullException>(() =>
            LzssDecoder.DecodeToEnd(null!, output, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() =>
            LzssDecoder.DecodeToEnd(input, null!, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() =>
            LzssDecoder.DecodeToEnd(unreadableInput, output, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() =>
            LzssDecoder.DecodeToEnd(input, readOnlyOutput, TestContext.Current.CancellationToken));
        Assert.Equal(0, input.ReadCalls);
        Assert.Equal(0, output.WriteCalls);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
        Assert.True(readOnlyOutput.CanRead);
    }

    /// <summary>Authors literal groups independently of the production grammar.</summary>
    /// <param name="bytes">The exact desired decoded bytes.</param>
    /// <returns>One flag byte followed by each group of at most eight literals.</returns>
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

    /// <summary>Supplies deterministic cancellation/failure callbacks while rejecting seeks, lengths and flushing.</summary>
    private sealed class NonSeekingCallbackStream : Stream
    {
        private readonly Stream _inner;
        private readonly Action<int>? _afterRead;
        private readonly Action? _afterWrite;

        /// <summary>Borrows test-owned storage until this wrapper is explicitly disposed.</summary>
        /// <param name="inner">Test storage, closed only by explicit test cleanup.</param>
        /// <param name="afterRead">Optional callback after each physical read, including EOF.</param>
        /// <param name="afterWrite">Optional callback after each completed write.</param>
        internal NonSeekingCallbackStream(Stream inner, Action<int>? afterRead = null, Action? afterWrite = null)
        {
            _inner = inner;
            _afterRead = afterRead;
            _afterWrite = afterWrite;
        }

        /// <summary>Records whether the test has explicitly retired this wrapper.</summary>
        internal bool IsDisposed { get; private set; }

        /// <inheritdoc />
        public override bool CanRead => !IsDisposed && _inner.CanRead;
        /// <inheritdoc />
        public override bool CanSeek => false;
        /// <inheritdoc />
        public override bool CanWrite => !IsDisposed && _inner.CanWrite;
        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Runs a callback after a real read so cancellation can occur inside borrowed I/O.</summary>
        /// <param name="buffer">The decoder's bounded destination.</param>
        /// <returns>The original number of bytes read.</returns>
        public override int Read(Span<byte> buffer)
        {
            var count = _inner.Read(buffer);
            _afterRead?.Invoke(count);
            return count;
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        /// <summary>Runs a callback after a completed bounded write.</summary>
        /// <param name="buffer">The decoded prefix written to the original test storage.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _inner.Write(buffer);
            _afterWrite?.Invoke();
        }

        /// <inheritdoc />
        public override void Flush() => throw new InvalidOperationException("The decoder must not flush borrowed output.");
        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Records explicit test cleanup and then retires the wrapped storage.</summary>
        /// <param name="disposing">Whether managed test storage is being explicitly retired.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                IsDisposed = true;
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
