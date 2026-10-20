using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises complete DSP admission, independent literal PCM, replay and retryable encoded-input ownership.</summary>
public sealed class DspAudioSourceTests
{
    private static readonly float[] AlternatingStart = [5 / 32768f, 6 / 32768f];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CompleteAdmissionAndUnevenReadsPreserveLiteralPartialFrame()
    {
        var bytes = BuildData();
        using var input = new ObservedStream(bytes) { MaximumRead = 3 };
        await using var source = new DspAudioSource(input, leaveOpen: true, cancellationToken: Token);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.Equal(1, input.EofReads);
        Assert.Equal(29, source.FrameCount);
        Assert.Equal(32000, source.SampleRate);
        Assert.Equal(1, source.Channels);
        Assert.Equal(DecodedMediaSeekKind.Replay, source.SeekKind);
        var actual = new List<float>();
        foreach (var length in new[] { 3, 13, 17 })
        {
            var chunk = Enumerable.Repeat(123f, length).ToArray();
            var count = await source.ReadAsync(chunk, Token);
            actual.AddRange(chunk.AsSpan(0, count).ToArray());
            Assert.All(chunk.AsSpan(count).ToArray(), value => Assert.Equal(123f, value));
        }
        Assert.Equal(LiteralPcm().Select(value => value / 32768f), actual);
        Assert.Equal(29, source.FramePosition);
        Assert.Equal(0, await source.ReadAsync(new float[3], Token));
        Assert.False(input.Closed);
    }

    [Theory]
    [InlineData(7, 32767, 32767)]
    [InlineData(-8, -32768, -32768)]
    public async Task WideAccumulatorRetainsSignBeforeClamping(int nibble, short history, short expected)
    {
        var bytes = BuildData(1);
        bytes[0x3F] = bytes[96] = 0x1F;
        bytes[97] = (byte)((nibble & 15) << 4);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x20), short.MaxValue);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x22), short.MaxValue);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x40), history);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x42), history);
        await using var source = new DspAudioSource(new MemoryStream(bytes, writable: false), cancellationToken: Token);
        var sample = new float[1];

        Assert.Equal(1, await source.ReadAsync(sample, Token));

        Assert.Equal(expected / 32768f, sample[0]);
        Assert.Equal(0, await source.ReadAsync(sample, Token));
    }

    [Fact]
    public async Task ReplayReconstructsHistoryAtEveryBoundaryAndClampsAtAuthoredEnd()
    {
        await using var source = new DspAudioSource(new MemoryStream(BuildData(), writable: false), cancellationToken: Token);
        var expected = LiteralPcm();
        foreach (var target in new long[] { 0, 1, 13, 14, 15, 28, 29, 100 })
        {
            var actual = await source.SeekAsync(target, Token);
            Assert.Equal(Math.Min(target, 29), actual);
            Assert.Equal(actual, source.FramePosition);
            var samples = new float[3];
            var count = await source.ReadAsync(samples, Token);
            var remaining = expected.Skip((int)actual).Take(3).Select(value => value / 32768f).ToArray();
            Assert.Equal(remaining.Length, count);
            Assert.Equal(remaining, samples.AsSpan(0, count).ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoopFlagRemainsOneAuthoredPass(bool looping)
    {
        var bytes = BuildData();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x0C), looping ? (ushort)1 : (ushort)0);
        await using var source = new DspAudioSource(new MemoryStream(bytes, writable: false), cancellationToken: Token);
        var samples = new float[100];
        Assert.Equal(29, await source.ReadAsync(samples, Token));
        Assert.Equal(LiteralPcm().Select(value => value / 32768f), samples.AsSpan(0, 29).ToArray());
        Assert.Equal(0, await source.ReadAsync(samples, Token));
    }

    [Fact]
    public async Task InterruptedReadRequiresSuccessfulReplayAndPreservesOriginalFailure()
    {
        using var input = new ObservedStream(BuildData());
        await using var source = new DspAudioSource(input, leaveOpen: true, cancellationToken: Token);
        var failure = new IOException("original DSP read failure");
        input.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => source.ReadAsync(new float[1], Token).AsTask()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(new float[1], Token).AsTask());
        input.ReadFailure = null;
        Assert.Equal(0, await source.SeekAsync(0, Token));
        var sample = new float[1];
        Assert.Equal(1, await source.ReadAsync(sample, Token));
        Assert.Equal(-7 / 32768f, sample[0]);
    }

    [Fact]
    public async Task CanceledReplayRetainsTokenAndDoesNotPublishReadablePartialState()
    {
        using var input = new ObservedStream(BuildData());
        await using var source = new DspAudioSource(input, leaveOpen: true, cancellationToken: Token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        input.AfterRead = cancellation.Cancel;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.SeekAsync(15, cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(new float[1], Token).AsTask());
        input.AfterRead = null;
        Assert.Equal(14, await source.SeekAsync(14, Token));
        var samples = new float[2];
        Assert.Equal(2, await source.ReadAsync(samples, Token));
        Assert.Equal(AlternatingStart, samples);
    }

    [Fact]
    public async Task IdentityDoesNotConsumePlaybackAndOwnedCloseCanBeRetried()
    {
        using var input = new ObservedStream(BuildData());
        var source = new DspAudioSource(input, cancellationToken: Token);
        var before = input.BytesRead;
        var identity = await source.GetAnalysisIdentityAsync(Token);
        Assert.NotNull(identity);
        Assert.Equal(identity, await source.GetAnalysisIdentityAsync(Token));
        Assert.Equal(before, input.BytesRead);
        Assert.Equal(0, source.FramePosition);
        var failure = new IOException("close is temporarily blocked");
        input.CloseFailure = failure;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        input.CloseBlocker = gate.Task;
        var first = source.DisposeAsync().AsTask();
        var second = source.DisposeAsync().AsTask();
        try { Assert.Same(first, second); }
        finally { gate.TrySetResult(); }
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => first));
        Assert.Equal(1, input.CloseAttempts);
        Assert.False(input.Closed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.ReadAsync(new float[1], Token).AsTask());
        input.CloseFailure = null;
        input.CloseBlocker = null;
        await source.DisposeAsync();
        Assert.True(input.Closed);
        Assert.Equal(2, input.CloseAttempts);
    }

    [Fact]
    public async Task FailedAdmissionRetainsItsFailedInputCloseWithoutReplacingIoFailure()
    {
        using var input = new ObservedStream(BuildData());
        var original = new IOException("source admission failed");
        var cleanup = new IOException("source close failed");
        input.ReadFailure = original;
        input.CloseFailure = cleanup;

        var failure = Assert.Throws<IOException>(() => new DspAudioSource(input, cancellationToken: Token));

        Assert.Same(original, failure);
        Assert.Same(cleanup, failure.Data["DspAudioSource.CleanupFailure"]);
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Equal(1, input.CloseAttempts);
        Assert.False(input.Closed);
        input.CloseFailure = null;
        await retained.DisposeAsync();
        Assert.Equal(2, input.CloseAttempts);
        Assert.True(input.Closed);
    }

    [Fact]
    public void WarmedAdmissionAndConsumptionDoNotAllocateCompletePcm()
    {
        var bytes = BuildData(14 * 65_536);
        var buffer = new float[4096];
        _ = Consume(bytes, buffer);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var frames = Consume(bytes, buffer);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(14 * 65_536, frames);
        Assert.InRange(allocated, 0, 64 * 1024);
    }

    private static long Consume(byte[] bytes, float[] buffer)
    {
        using var input = new MemoryStream(bytes, writable: false);
        var source = new DspAudioSource(input, leaveOpen: true, cancellationToken: Token);
        long frames = 0;
        while (true)
        {
            var pending = source.ReadAsync(buffer, Token);
            if (!pending.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException("DSP allocation witness requires synchronous successful read completion.");
            }
            var read = pending.GetAwaiter().GetResult();
            if (read == 0)
            {
                break;
            }
            frames += read;
        }
        var retirement = source.DisposeAsync();
        if (!retirement.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("Borrowed DSP allocation witness requires synchronous successful retirement.");
        }
        retirement.GetAwaiter().GetResult();
        return frames;
    }

    internal static short[] LiteralPcm() =>
        [.. Enumerable.Range(-7, 14).Select(value => (short)value),
         .. Enumerable.Range(0, 14).Select(index => (short)(5 + index % 2)), 8];

    internal static byte[] BuildData(int sampleCount = 29)
    {
        var frames = (sampleCount + 13) / 14;
        var bytes = new byte[96 + frames * 8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)sampleCount);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(frames * 16));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 32000);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x22), 2048);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(0x24), 2048);
        ReadOnlySpan<byte> packed = [0x9A, 0xBC, 0xDE, 0xF0, 0x12, 0x34, 0x56];
        packed.CopyTo(bytes.AsSpan(97));
        if (frames > 1)
        {
            bytes[104] = 0x10;
        }
        if (frames > 2)
        {
            bytes[112] = 0x21;
            bytes.AsSpan(113, 7).Fill(0x11);
        }
        return bytes;
    }

    internal sealed class ObservedStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes, writable: false);
        internal int MaximumRead { get; init; } = int.MaxValue;
        internal bool ExposeSeek { get; init; } = true;
        internal Action? AfterRead { get; set; }
        internal Exception? ReadFailure { get; set; }
        internal Exception? PositionFailure { get; set; }
        internal Exception? LengthFailure { get; set; }
        internal Exception? CloseFailure { get; set; }
        internal Task? CloseBlocker { get; set; }
        internal long BytesRead { get; private set; }
        internal int EofReads { get; private set; }
        internal int MaximumRequest { get; private set; }
        internal int CloseAttempts { get; private set; }
        internal bool Closed { get; private set; }
        public override bool CanRead => _inner.CanRead;
        public override bool CanWrite => false;
        public override bool CanSeek => ExposeSeek && _inner.CanSeek;
        public override long Length
        {
            get
            {
                if (LengthFailure is { } failure)
                {
                    throw failure;
                }
                if (!ExposeSeek)
                {
                    throw new NotSupportedException();
                }
                return _inner.Length;
            }
        }
        public override long Position
        {
            get
            {
                if (PositionFailure is { } failure)
                {
                    throw failure;
                }
                if (!ExposeSeek)
                {
                    throw new NotSupportedException();
                }
                return _inner.Position;
            }
            set
            {
                if (PositionFailure is { } failure)
                {
                    throw failure;
                }
                if (!ExposeSeek)
                {
                    throw new NotSupportedException();
                }
                _inner.Position = value;
            }
        }
        public override int Read(Span<byte> buffer)
        {
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
            var read = _inner.Read(buffer[..Math.Min(buffer.Length, MaximumRead)]);
            BytesRead += read;
            if (read == 0)
            {
                EofReads++;
            }
            AfterRead?.Invoke();
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        public override ValueTask DisposeAsync()
        {
            CloseAttempts++;
            if (CloseBlocker is { } blocker)
            {
                return new ValueTask(CloseWhenReleasedAsync(blocker));
            }
            if (CloseFailure is { } failure)
            {
                return ValueTask.FromException(failure);
            }
            return base.DisposeAsync();
        }
        private async Task CloseWhenReleasedAsync(Task blocker)
        {
            await blocker.WaitAsync(Token);
            if (CloseFailure is { } failure)
            {
                throw failure;
            }
            await base.DisposeAsync();
        }
        public override long Seek(long offset, SeekOrigin origin) =>
            ExposeSeek ? _inner.Seek(offset, origin) : throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            Closed = true;
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
