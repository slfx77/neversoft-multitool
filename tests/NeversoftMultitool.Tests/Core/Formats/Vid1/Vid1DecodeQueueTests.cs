using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises the portable decode worker with controlled pixels, stalls and startup time.</summary>
public sealed class Vid1DecodeQueueTests
{
    /// <summary>Queue depth and actual reused storage stay bounded, including below the normal pool budget.</summary>
    [Fact]
    public async Task QueueAndReusedPixelStorageRespectBothNormalAndReducedBudgets()
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        foreach (var capacity in new[] { 32, 4 })
        {
            const int frameBytes = 8;
            const int frameCount = 96;
            var next = 0;
            var maximumBytes = (capacity + 1L) * frameBytes;
            await using var queue = new Vid1DecodeQueue(2, 1, frameCount, 25,
                (pixels, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FillBgra(pixels, next++);
                    return true;
                },
                (target, _) => next = target,
                maximumBufferBytes: maximumBytes);

            // No consumer runs yet: reaching capacity is a stable state, not a sampled peak.
            while (queue.QueuedFrameCount < queue.QueueCapacity)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }

            Assert.Equal(Math.Min(24, capacity), queue.QueueCapacity);
            Assert.Equal(capacity, queue.BufferCapacity);
            Assert.Equal(queue.QueueCapacity, queue.QueuedFrameCount);
            Assert.Equal(maximumBytes, queue.AllocatedPixelBytes);
            var arrays = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
            for (var ordinal = 0; ordinal < frameCount; ordinal++)
            {
                var frame = Assert.IsType<VideoFrame>(await queue.ReadAsync(token));
                AssertPixels(frame, ordinal);
                Assert.Equal(TimeSpan.FromSeconds(ordinal / 25d), frame.Timestamp);
                Assert.Equal(TimeSpan.FromSeconds(1d / 25), frame.Duration);
                Assert.True(MemoryMarshal.TryGetArray(frame.Image.Pixels, out var storage));
                arrays.Add(Assert.IsType<byte[]>(storage.Array));
                Assert.InRange(queue.QueuedFrameCount, 0, queue.QueueCapacity);
            }

            Assert.Null(await queue.ReadAsync(token));
            Assert.Equal(capacity, arrays.Count);
            Assert.Equal(maximumBytes, queue.AllocatedPixelBytes);
        }
    }

    /// <summary>Five available frames do not start playback; the sixth starts it without elapsed clock time.</summary>
    [Fact]
    public async Task PrimeWaitsForSixFramesWithoutWaitingForTheEntireQueue()
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        using var releaseSixth = new ManualResetEventSlim();
        var sixthEntered = NewSignal();
        var seventhEntered = NewSignal();
        var clock = new Vid1QueueTestClock();
        var next = 0;
        await using var queue = new Vid1DecodeQueue(2, 1, 20, 25,
            (pixels, cancellationToken) =>
            {
                var ordinal = next++;
                if (ordinal == 5)
                {
                    sixthEntered.TrySetResult();
                    releaseSixth.Wait(cancellationToken);
                }
                else if (ordinal == 6)
                {
                    seventhEntered.TrySetResult();
                    cancellationToken.WaitHandle.WaitOne();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                FillBgra(pixels, ordinal);
                return true;
            }, (target, _) => next = target, clock);

        var prime = queue.PrimeAsync(token);
        await sixthEntered.Task.WaitAsync(token);
        Assert.Equal(5, queue.QueuedFrameCount);
        Assert.False(prime.IsCompleted);
        releaseSixth.Set();
        await prime.WaitAsync(token);
        await seventhEntered.Task.WaitAsync(token);
        Assert.Equal(6, queue.QueuedFrameCount);
        Assert.Equal(0, clock.GetTimestamp());
    }

    /// <summary>A full reduced queue admits initial playback and seeking without waiting for an unreachable sixth frame.</summary>
    /// <param name="capacity">The admitted one- or four-frame pool.</param>
    /// <param name="seek">Whether readiness follows a fresh seek instead of initial playback.</param>
    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    public async Task FullReducedQueueAdmitsPlaybackAndSeekWithoutElapsedTime(int capacity, bool seek)
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        using var releaseLast = new ManualResetEventSlim();
        var lastEntered = NewSignal();
        var clock = new Vid1QueueTestClock();
        var target = seek ? 8 : 0;
        var next = 0;
        await using var queue = new Vid1DecodeQueue(2, 1, 20, 25,
            (pixels, cancellationToken) =>
            {
                var ordinal = next++;
                if (ordinal == target + capacity - 1)
                {
                    lastEntered.TrySetResult();
                    releaseLast.Wait(cancellationToken);
                }
                FillBgra(pixels, ordinal);
                return true;
            }, (ordinal, _) => next = ordinal, clock, (capacity + 1L) * 8);

        Task<int>? seeking = null;
        Task readiness;
        if (seek)
        {
            seeking = queue.SeekAsync(target, token);
            readiness = seeking;
        }
        else
        {
            readiness = queue.PrimeAsync(token);
        }
        await lastEntered.Task.WaitAsync(token);
        Assert.Equal(capacity - 1, queue.QueuedFrameCount);
        Assert.False(readiness.IsCompleted);
        releaseLast.Set();
        await readiness.WaitAsync(token);
        if (seeking is not null)
        {
            Assert.Equal(target, await seeking);
        }
        Assert.Equal(capacity, queue.QueuedFrameCount);
        Assert.Equal(0, clock.GetTimestamp());
        Assert.Equal((capacity + 1L) * 8, queue.AllocatedPixelBytes);
        var frame = Assert.IsType<VideoFrame>(await queue.ReadAsync(token));
        AssertPixels(frame, target);
        Assert.Equal(TimeSpan.FromSeconds(target / 25d), frame.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(1d / 25), frame.Duration);
    }

    /// <summary>A blocked first decode cannot keep the startup deferral open beyond the manual 500 ms deadline.</summary>
    [Fact]
    public async Task PrimeTimesOutAtExactlyFiveHundredMilliseconds()
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        var entered = NewSignal();
        var clock = new Vid1QueueTestClock();
        await using var queue = new Vid1DecodeQueue(2, 1, 20, 25,
            (_, cancellationToken) =>
            {
                entered.TrySetResult();
                cancellationToken.WaitHandle.WaitOne();
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }, static (target, _) => target, clock);

        var prime = queue.PrimeAsync(token);
        await entered.Task.WaitAsync(token);
        await clock.WaitForTimerAsync(token);
        clock.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(prime.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await prime.WaitAsync(token);
        Assert.Equal(0, queue.QueuedFrameCount);
    }

    /// <summary>Failure preserves unmodified last-good RGBA through declared EOF, but cannot invent a first frame.</summary>
    [Fact]
    public async Task DecodeFalseAndExceptionsHoldLastGoodOnlyWhenOneExists()
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        foreach (var throws in new[] { false, true })
        {
            foreach (var hasGoodFrame in new[] { false, true })
            {
                var calls = 0;
                await using var queue = new Vid1DecodeQueue(2, 1, 4, 25,
                    (pixels, _) =>
                    {
                        if (++calls == 1 && hasGoodFrame)
                        {
                            FillBgra(pixels, 7);
                            return true;
                        }

                        pixels.Span.Fill(0xcc);
                        if (throws)
                        {
                            throw new InvalidDataException("Synthetic decode failure after partial output.");
                        }

                        return false;
                    }, static (target, _) => target);

                await queue.PrimeAsync(token);
                if (hasGoodFrame)
                {
                    for (var ordinal = 0; ordinal < 4; ordinal++)
                    {
                        var frame = Assert.IsType<VideoFrame>(await queue.ReadAsync(token));
                        AssertPixels(frame, 7);
                        Assert.Equal(TimeSpan.FromSeconds(ordinal / 25d), frame.Timestamp);
                    }
                }

                Assert.Null(await queue.ReadAsync(token));
                if (!hasGoodFrame)
                {
                    Assert.Equal(1, calls);
                }
            }
        }
    }

    /// <summary>Cancellation and disposal await the active callback; seeking after cancellation starts a usable generation.</summary>
    [Fact]
    public async Task CanceledReadAndDisposalDrainBlockedDecodeAndSeekRecovers()
    {
        using var watchdog = CreateWatchdog();
        var token = watchdog.Token;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var releaseCanceledDecode = new ManualResetEventSlim();
        using var releaseDisposedDecode = new ManualResetEventSlim();
        var firstEntered = NewSignal();
        var firstCanceled = NewSignal();
        var secondEntered = NewSignal();
        var secondCanceled = NewSignal();
        var clock = new Vid1QueueTestClock();
        var recovered = false;
        var next = 0;
        var exits = 0;
        var queue = new Vid1DecodeQueue(2, 1, 8, 25,
            (pixels, cancellationToken) =>
            {
                if (!recovered)
                {
                    firstEntered.TrySetResult();
                    using var registration = cancellationToken.Register(() => firstCanceled.TrySetResult());
                    releaseCanceledDecode.Wait(token);
                    Interlocked.Increment(ref exits);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                else if (next == 3)
                {
                    secondEntered.TrySetResult();
                    using var registration = cancellationToken.Register(() => secondCanceled.TrySetResult());
                    releaseDisposedDecode.Wait(token);
                    Interlocked.Increment(ref exits);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                FillBgra(pixels, next++);
                return true;
            },
            (target, _) =>
            {
                recovered = true;
                return next = target;
            }, clock);

        try
        {
            await firstEntered.Task.WaitAsync(token);
            var read = ReadFrameAsync(queue, caller.Token);
            await caller.CancelAsync();
            await firstCanceled.Task.WaitAsync(token);
            Assert.False(read.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref exits));
            releaseCanceledDecode.Set();
            var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(token));
            Assert.Equal(caller.Token, canceled.CancellationToken);
            Assert.Equal(1, Volatile.Read(ref exits));

            var seek = queue.SeekAsync(2, token);
            await secondEntered.Task.WaitAsync(token);
            await clock.WaitForTimerAsync(token);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            Assert.Equal(2, await seek.WaitAsync(token));
            var frame = Assert.IsType<VideoFrame>(await queue.ReadAsync(token));
            AssertPixels(frame, 2);
            Assert.Equal(TimeSpan.FromSeconds(2d / 25), frame.Timestamp);
            var disposal = queue.DisposeAsync().AsTask();
            await secondCanceled.Task.WaitAsync(token);
            Assert.False(disposal.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref exits));
            releaseDisposedDecode.Set();
            await disposal.WaitAsync(token);
            Assert.Equal(2, Volatile.Read(ref exits));
        }
        finally
        {
            releaseCanceledDecode.Set();
            releaseDisposedDecode.Set();
            await queue.DisposeAsync();
        }
    }

    /// <summary>Bounds controlled blocking tests and propagates cancellation from the test runner.</summary>
    private static CancellationTokenSource CreateWatchdog()
    {
        var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(5));
        return watchdog;
    }

    /// <summary>Creates a gate whose continuations cannot reenter the worker while it holds test state.</summary>
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Consumes the single-use decoder operation once while exposing a repeatably observable test task.</summary>
    private static async Task<VideoFrame?> ReadFrameAsync(Vid1DecodeQueue queue, CancellationToken token)
        => await queue.ReadAsync(token);

    /// <summary>Writes an ordinal-specific opaque BGRA pattern to detect channel order and slot reuse errors.</summary>
    private static void FillBgra(Memory<byte> pixels, int ordinal)
    {
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels.Span[offset] = (byte)(ordinal + 1);
            pixels.Span[offset + 1] = (byte)(ordinal + 2);
            pixels.Span[offset + 2] = (byte)(ordinal + 3);
            pixels.Span[offset + 3] = 255;
        }
    }

    /// <summary>Checks the complete expected RGBA image independently of the queue's conversion code.</summary>
    private static void AssertPixels(VideoFrame frame, int ordinal)
    {
        Assert.Equal(2, frame.Image.Width);
        Assert.Equal(1, frame.Image.Height);
        Assert.Equal(new byte[]
        {
            (byte)(ordinal + 3), (byte)(ordinal + 2), (byte)(ordinal + 1), 255,
            (byte)(ordinal + 3), (byte)(ordinal + 2), (byte)(ordinal + 1), 255
        }, frame.Image.Pixels.ToArray());
    }
}
