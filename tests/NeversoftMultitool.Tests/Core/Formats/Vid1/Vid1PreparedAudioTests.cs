using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises first-frame readiness, bounded streamed PCM, replay and exact decoder ownership without an external codec.</summary>
public sealed class Vid1PreparedAudioTests
{
    /// <summary>Preparation publishes one complete frame before producer EOF and defers a known count until validated completion.</summary>
    [Fact]
    public async Task FirstFrameIsReadyBeforeProducerEofAndCountRequiresSuccessfulCompletion()
    {
        var token = TestContext.Current.CancellationToken;
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new Vid1PlaybackTestStream(PcmBytes(6)) { MaximumReadBytes = 3, EofValidation = complete.Task };
        var input = new Vid1DecodedMediaInputOwner();
        var owner = new Vid1PlaybackTestOwner(stream, input);
        await using var audio = new Vid1PreparedAudio(32000, 2);
        CancellationToken producerToken = default;
        await audio.PrepareAsync(cancellation =>
        {
            producerToken = cancellation;
            return Open(stream, owner, cancellation);
        }, token).WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(32000, audio.SampleRate);
        Assert.Equal(2, audio.Channels);
        Assert.Equal(DecodedMediaSeekKind.Replay, audio.SeekKind);
        Assert.False(producerToken.IsCancellationRequested);
        Assert.False(complete.Task.IsCompleted);
        Assert.Equal(4, stream.BytesRead);
        Assert.Equal(0L, audio.FramePosition);
        Assert.Null(audio.FrameCount);
        var samples = new float[2];
        for (var frame = 0; frame < 3; frame++)
        {
            Assert.Equal(2, await audio.ReadAsync(samples, token));
            AssertSamples(samples, frame * 2);
            Assert.Equal(frame + 1L, audio.FramePosition);
            Assert.Null(audio.FrameCount);
        }

        var pendingEof = audio.ReadAsync(samples, token);
        var eof = pendingEof.AsTask();
        try
        {
            await stream.EofReached.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(eof.IsCompleted);
            Assert.Null(audio.FrameCount);
            Assert.Equal(0, owner.DisposeAttempts);
            Assert.Equal(0, input.Disposals);
        }
        finally
        {
            complete.TrySetResult();
        }
        Assert.Equal(0, await eof.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Equal(3L, audio.FrameCount);
        await audio.DisposeAsync();
        Assert.True(stream.WasDisposed);
        Assert.Equal(1, owner.DisposeAttempts);
        Assert.Equal(1, input.Disposals);
    }

    /// <summary>Independent signed samples remain exact through bounded reads, backward replay and EOF-clamped seeks.</summary>
    [Fact]
    public async Task CompletePcmRetainsSamplesBoundedReadsAndReplaySeeks()
    {
        var token = TestContext.Current.CancellationToken;
        const int frames = 20000;
        var bytes = PcmBytes(frames * 2);
        var streams = new List<Vid1PlaybackTestStream>();
        var owners = new List<Vid1PlaybackTestOwner>();
        await using var audio = new Vid1PreparedAudio(32000, 2);
        Assert.Null(audio.FrameCount);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(new float[2], token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.SeekAsync(0, token));
        await audio.PrepareAsync(cancellation =>
        {
            Assert.All(streams, prior => Assert.True(prior.WasDisposed));
            var stream = new Vid1PlaybackTestStream(bytes);
            var owner = new Vid1PlaybackTestOwner(stream);
            streams.Add(stream);
            owners.Add(owner);
            return Open(stream, owner, cancellation);
        }, token);

        var samples = new float[frames * 2];
        var total = 0;
        while (total < samples.Length)
        {
            Array.Fill(samples, float.NaN);
            var count = await audio.ReadAsync(samples, token);
            Assert.InRange(count, 2, PcmStreamAudioSource.MaximumBufferBytes / sizeof(short));
            AssertSamples(samples.AsSpan(0, count), total);
            Assert.All(samples.Skip(count), sample => Assert.True(float.IsNaN(sample)));
            total += count;
            Assert.Equal(total / 2L, audio.FramePosition);
            Assert.Null(audio.FrameCount);
        }
        Assert.Equal(frames * 2, total);
        Assert.Equal(0, await audio.ReadAsync(samples, token));
        Assert.Equal((long)frames, audio.FrameCount);
        Assert.Equal(11L, await audio.SeekAsync(11, token));
        Assert.True(streams[0].WasDisposed);
        var small = new float[8];
        var received = await audio.ReadAsync(small, token);
        Assert.InRange(received, 2, small.Length);
        AssertSamples(small.AsSpan(0, received), 22);
        Assert.Equal(11L + received / 2, audio.FramePosition);
        Assert.Equal((long)frames, await audio.SeekAsync(frames + 100L, token));
        Assert.Equal(0, await audio.ReadAsync(small, token));
        Assert.All(streams, stream => Assert.InRange(stream.MaximumRequest, 1, PcmStreamAudioSource.MaximumBufferBytes));
        await audio.DisposeAsync();
        Assert.All(streams, stream => Assert.True(stream.WasDisposed));
        Assert.All(owners, owner => Assert.Equal(1, owner.DisposeAttempts));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await audio.ReadAsync(small, token));
    }

    /// <summary>Pre-cancellation preserves its original token and never invokes the decoder factory.</summary>
    [Fact]
    public async Task PreCanceledPreparationDoesNotInvokeProducer()
    {
        await using var audio = new Vid1PreparedAudio(22050, 1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var invoked = false;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => audio.PrepareAsync(_ =>
        {
            invoked = true;
            throw new InvalidOperationException("A pre-canceled factory must not run.");
        }, cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(invoked);
        Assert.Null(audio.FrameCount);
        Assert.Equal(0L, audio.FramePosition);
    }

    /// <summary>Empty input or an incomplete first frame cannot publish readiness and still releases the exact decoder owner.</summary>
    /// <param name="byteCount">No PCM or an incomplete stereo frame.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task InvalidFirstFrameCannotPublishAndFailedPreparationCanRetire(int byteCount)
    {
        var token = TestContext.Current.CancellationToken;
        using var stream = new Vid1PlaybackTestStream(new byte[byteCount]);
        var input = new Vid1DecodedMediaInputOwner();
        var owner = new Vid1PlaybackTestOwner(stream, input);
        await using var audio = new Vid1PreparedAudio(32000, 2);
        var failure = await Record.ExceptionAsync(() => audio.PrepareAsync(cancellation => Open(stream, owner, cancellation), token));
        Assert.True(failure is InvalidDataException or EndOfStreamException,
            $"Expected malformed PCM failure, received {failure?.GetType().Name ?? "success"}.");
        Assert.Equal(0L, audio.FramePosition);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(new float[2], token));
        await audio.DisposeAsync();
        Assert.True(stream.WasDisposed);
        Assert.Equal(1, owner.DisposeAttempts);
        Assert.Equal(1, input.Disposals);
    }

    /// <summary>A factory failure retains the original cause and cannot publish usable PCM.</summary>
    [Fact]
    public async Task ProducerFailureRetainsIdentity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var audio = new Vid1PreparedAudio(32000, 1);
        var expected = new IOException("Synthetic VID1 decoder launch failure.");
        var actual = await Assert.ThrowsAsync<IOException>(() => audio.PrepareAsync(_ => throw expected, token));
        Assert.Same(expected, actual);
        Assert.Null(audio.FrameCount);
        Assert.Equal(0L, audio.FramePosition);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(new float[1], token));
    }

    /// <summary>A decoder error after valid PCM cannot become successful EOF and explicit replay recovers through a new owner.</summary>
    [Fact]
    public async Task LateDecoderFailureCannotPublishEofAndReplayRecovers()
    {
        var token = TestContext.Current.CancellationToken;
        var expected = new InvalidDataException("Synthetic decoder failed after its PCM prefix.");
        using var first = new Vid1PlaybackTestStream(PcmBytes(2)) { EofFailure = expected };
        using var second = new Vid1PlaybackTestStream(PcmBytes(4));
        var firstOwner = new Vid1PlaybackTestOwner(first);
        var secondOwner = new Vid1PlaybackTestOwner(second);
        var opens = 0;
        await using var audio = new Vid1PreparedAudio(32000, 2);
        await audio.PrepareAsync(cancellation =>
        {
            if (++opens == 1)
            {
                return Open(first, firstOwner, cancellation);
            }
            Assert.True(first.WasDisposed);
            return Open(second, secondOwner, cancellation);
        }, token);
        var samples = new float[2];
        Assert.Equal(2, await audio.ReadAsync(samples, token));
        AssertSamples(samples, 0);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () => await audio.ReadAsync(samples, token));
        Assert.Same(expected, failure);
        Assert.Null(audio.FrameCount);
        Assert.Equal(1L, audio.FramePosition);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(samples, token));
        Assert.Equal(0L, await audio.SeekAsync(0, token));
        Assert.Equal(2, opens);
        Assert.Equal(2, await audio.ReadAsync(samples, token));
        AssertSamples(samples, 0);
        Assert.Equal(2, await audio.ReadAsync(samples, token));
        AssertSamples(samples, 2);
        Assert.Equal(0, await audio.ReadAsync(samples, token));
        Assert.Equal(2L, audio.FrameCount);
    }

    /// <summary>Concurrent retirement cancels the held first-frame read but retains input until that read has actually returned.</summary>
    [Fact]
    public async Task DisposalCancelsAndDrainsPreparationBeforeReleasingInput()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new Vid1PlaybackTestStream(PcmBytes(2))
        {
            BeforeRead = async cancellation =>
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    await release.Task.WaitAsync(token);
                    throw;
                }
                finally
                {
                    returned.TrySetResult();
                }
            }
        };
        var input = new Vid1DecodedMediaInputOwner();
        var owner = new Vid1PlaybackTestOwner(stream, input)
        {
            BeforeRelease = () => Assert.True(returned.Task.IsCompleted)
        };
        await using var audio = new Vid1PreparedAudio(32000, 2);
        var preparation = audio.PrepareAsync(cancellation => Open(stream, owner, cancellation), token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var firstRelease = audio.DisposeAsync();
            var secondRelease = audio.DisposeAsync();
            var retirement = firstRelease.AsTask();
            Assert.Same(retirement, secondRelease.AsTask());
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(retirement.IsCompleted);
            Assert.False(stream.WasDisposed);
            Assert.Equal(0, input.Disposals);
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparation);
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(stream.WasDisposed);
            Assert.Equal(1, owner.DisposeAttempts);
            Assert.Equal(1, input.Disposals);
        }
        finally
        {
            release.TrySetResult();
            _ = await Record.ExceptionAsync(() => preparation);
            await audio.DisposeAsync();
        }
    }

    /// <summary>A failed owner retirement holds the borrowed output and source prerequisite until the same owner can retry.</summary>
    [Fact]
    public async Task FailedRetirementPreservesInputAndRetriesOnlyTheUnfinishedOwner()
    {
        var token = TestContext.Current.CancellationToken;
        using var stream = new Vid1PlaybackTestStream(PcmBytes(4));
        var input = new Vid1DecodedMediaInputOwner();
        var owner = new Vid1PlaybackTestOwner(stream, input) { FailuresRemaining = 1 };
        await using var audio = new Vid1PreparedAudio(32000, 1);
        await audio.PrepareAsync(cancellation => Open(stream, owner, cancellation), token);
        Assert.Same(owner.Failure, await Assert.ThrowsAsync<IOException>(async () => await audio.DisposeAsync()));
        Assert.False(stream.WasDisposed);
        Assert.Equal(0, input.Disposals);
        Assert.Equal(1, owner.DisposeAttempts);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await audio.ReadAsync(new float[1], token));
        await audio.DisposeAsync();
        await audio.DisposeAsync();
        Assert.True(stream.WasDisposed);
        Assert.Equal(2, owner.DisposeAttempts);
        Assert.Equal(1, input.Disposals);
    }

    /// <summary>Replay cannot create a replacement while the old process owner still retains a live input.</summary>
    [Fact]
    public async Task ReplayWaitsForSuccessfulPriorOwnerRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        using var first = new Vid1PlaybackTestStream(PcmBytes(4));
        using var second = new Vid1PlaybackTestStream(PcmBytes(4));
        var firstOwner = new Vid1PlaybackTestOwner(first) { FailuresRemaining = 1 };
        var secondOwner = new Vid1PlaybackTestOwner(second);
        var opens = 0;
        await using var audio = new Vid1PreparedAudio(32000, 1);
        await audio.PrepareAsync(cancellation =>
        {
            if (++opens == 1)
            {
                return Open(first, firstOwner, cancellation);
            }
            Assert.True(first.WasDisposed);
            return Open(second, secondOwner, cancellation);
        }, token);
        Assert.Same(firstOwner.Failure, await Assert.ThrowsAsync<IOException>(async () => await audio.SeekAsync(1, token)));
        Assert.Equal(1, opens);
        Assert.False(first.WasDisposed);
        Assert.Equal(1L, await audio.SeekAsync(1, token));
        Assert.Equal(2, opens);
        Assert.Equal(2, firstOwner.DisposeAttempts);
        var sample = new float[1];
        Assert.Equal(1, await audio.ReadAsync(sample, token));
        AssertSamples(sample, 1);
    }

    /// <summary>Canceling a replacement replay preserves the published position, retires that decoder and permits a clean explicit retry.</summary>
    [Fact]
    public async Task CanceledReplayDrainsReplacementAndDoesNotPublishItsPosition()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = new Vid1PlaybackTestStream(PcmBytes(8));
        using var second = new Vid1PlaybackTestStream(PcmBytes(8))
        {
            BeforeRead = async readToken =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, readToken);
            }
        };
        using var third = new Vid1PlaybackTestStream(PcmBytes(8));
        var streams = new[] { first, second, third };
        var owners = streams.Select(stream => new Vid1PlaybackTestOwner(stream)).ToArray();
        var opens = 0;
        await using var audio = new Vid1PreparedAudio(32000, 2);
        await audio.PrepareAsync(openToken =>
        {
            if (opens > 0)
            {
                Assert.True(streams[opens - 1].WasDisposed);
            }
            var index = opens++;
            return Open(streams[index], owners[index], openToken);
        }, token);
        var samples = new float[2];
        Assert.Equal(2, await audio.ReadAsync(samples, token));
        Assert.Equal(1L, audio.FramePosition);
        var pendingSeek = audio.SeekAsync(3, cancellation.Token);
        var seeking = pendingSeek.AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(first.WasDisposed);
            Assert.False(second.WasDisposed);
            Assert.False(seeking.IsCompleted);
            await cancellation.CancelAsync();
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => seeking);
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.True(second.WasDisposed);
            Assert.Equal(1L, audio.FramePosition);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(samples, token));
            Assert.Equal(0L, await audio.SeekAsync(0, token));
            Assert.Equal(3, opens);
            Assert.Equal(2, await audio.ReadAsync(samples, token));
            AssertSamples(samples, 0);
        }
        finally
        {
            await cancellation.CancelAsync();
            _ = await Record.ExceptionAsync(() => seeking);
        }
        await audio.DisposeAsync();
        Assert.All(owners, owner => Assert.Equal(1, owner.DisposeAttempts));
    }

    /// <summary>Transfers one controlled output and owner only after the factory's cancellation check.</summary>
    /// <param name="stream">The borrowed output cursor.</param>
    /// <param name="owner">The owner transferred to production.</param>
    /// <param name="token">The factory's original cancellation token.</param>
    /// <returns>The decoder output and exact lifetime handle.</returns>
    private static Task<(Stream Output, IAsyncDisposable Owner)> Open(Vid1PlaybackTestStream stream,
        Vid1PlaybackTestOwner owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<(Stream, IAsyncDisposable)>((stream, owner));
    }

    /// <summary>Encodes an independent signed ramp with both extrema and changing adjacent channels.</summary>
    /// <param name="sampleCount">The number of interleaved samples to encode.</param>
    /// <returns>Exact little-endian signed 16-bit PCM.</returns>
    private static byte[] PcmBytes(int sampleCount)
    {
        var bytes = new byte[sampleCount * sizeof(short)];
        for (var index = 0; index < sampleCount; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * sizeof(short)), ExpectedSample(index));
        }
        return bytes;
    }

    /// <summary>Returns the fixture's sample from its absolute position without invoking a decoder.</summary>
    /// <param name="sampleIndex">The interleaved sample index.</param>
    /// <returns>A deterministic signed value covering the 16-bit range.</returns>
    private static short ExpectedSample(int sampleIndex) => (short)((sampleIndex * 31) % 65536 - 32768);

    /// <summary>Compares decoded samples with independently scaled fixture values at their original interleaved positions.</summary>
    /// <param name="samples">The complete returned samples.</param>
    /// <param name="firstSample">The first absolute interleaved sample index.</param>
    private static void AssertSamples(ReadOnlySpan<float> samples, int firstSample)
    {
        for (var index = 0; index < samples.Length; index++)
        {
            Assert.Equal(ExpectedSample(firstSample + index) / 32768f, samples[index]);
        }
    }
}
