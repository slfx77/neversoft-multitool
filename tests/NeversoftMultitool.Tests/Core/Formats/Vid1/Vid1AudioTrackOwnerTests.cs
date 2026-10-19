using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises lazy single-track preparation, cursor exclusivity and retryable audio retirement without a codec process.</summary>
public sealed class Vid1AudioTrackOwnerTests
{
    private static readonly string[] Catalog = ["audio:0", "audio:1"];
    private static readonly byte[] PartialOutputBytes = [1, 2];

    /// <summary>Catalog capture is independent, same-track admission preserves position, and switching retires before opening.</summary>
    [Fact]
    public async Task LazilySelectsOneTrackAndReusesItsExistingCursor()
    {
        var token = TestContext.Current.CancellationToken;
        string[] catalog = ["audio:0", "audio:1"];
        var first = new Vid1ObservedAudioSource();
        var second = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(catalog, (id, received) =>
        {
            Assert.Equal(token, received);
            calls++;
            if (id == "audio:1")
            {
                Assert.Equal(1, first.Disposals);
            }
            return Task.FromResult<ISeekableAudioSource>(id == "audio:0" ? first : second);
        });
        catalog[0] = "changed-after-capture";
        Assert.False(owner.IsReady);
        Assert.Null(owner.Current);
        Assert.Null(owner.CurrentTrackId);
        Assert.Equal(0, calls);

        Assert.Same(first, await owner.EnsureTrackAsync("audio:0", token));
        first.FramePosition = 37;
        Assert.Same(first, await owner.EnsureTrackAsync("audio:0", token));
        Assert.Equal(37, first.FramePosition);
        Assert.Equal(0, first.Seeks);
        Assert.Equal(1, calls);
        Assert.True(owner.IsReady);
        Assert.Equal("audio:0", owner.CurrentTrackId);
        Assert.Same(second, await owner.EnsureTrackAsync("audio:1", token));
        Assert.Equal(2, calls);
        Assert.Equal("audio:1", owner.CurrentTrackId);
        await owner.DisposeAsync();
        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Disposals);
    }

    /// <summary>Invalid or pre-canceled requests cannot retire the existing track or open another decoder.</summary>
    [Fact]
    public async Task RejectedAndPreCanceledRequestsPreserveReadyTrack()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            calls++;
            return Task.FromResult<ISeekableAudioSource>(source);
        });
        await owner.EnsureTrackAsync("audio:0", token);
        await Assert.ThrowsAsync<NotSupportedException>(async () => await owner.EnsureTrackAsync("AUDIO:0", token));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await owner.EnsureTrackAsync("audio:1", canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await owner.ClearAsync(canceled.Token));
        Assert.Same(source, owner.Current);
        Assert.Equal("audio:0", owner.CurrentTrackId);
        Assert.True(owner.IsReady);
        Assert.Equal(1, calls);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Blank and duplicate source identities are rejected without invoking the lazy factory.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("audio:0")]
    public void RejectsInvalidCatalogIdentity(string invalid)
    {
        string[] catalog = ["audio:0", invalid];
        Assert.Throws<ArgumentException>(() => new Vid1AudioTrackOwner(catalog,
            (_, _) => throw new InvalidOperationException("Catalog validation must not prepare a track.")));
    }

    /// <summary>A failed old-source release blocks all subsequent factory calls until that exact source actually retires.</summary>
    [Fact]
    public async Task FailedSwitchRetirementBlocksReplacementUntilRetrySucceeds()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource { DisposeFailuresRemaining = 2 };
        var second = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (id, _) =>
        {
            calls++;
            if (id == "audio:1")
            {
                Assert.Equal(3, first.Disposals);
            }
            return Task.FromResult<ISeekableAudioSource>(id == "audio:0" ? first : second);
        });
        await owner.EnsureTrackAsync("audio:0", token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var failure = await Assert.ThrowsAsync<IOException>(async () => await owner.EnsureTrackAsync("audio:1", token));
            Assert.Same(first.DisposeFailure, failure);
            Assert.Same(owner, failure.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.False(owner.IsReady);
            Assert.Null(owner.CurrentTrackId);
            Assert.Equal(1, calls);
        }
        Assert.Same(second, await owner.EnsureTrackAsync("audio:1", token));
        Assert.Equal(2, calls);
    }

    /// <summary>Factory failures transfer only an explicit partial owner, preserving the primary failure and blocking cursor reuse.</summary>
    [Fact]
    public async Task RetainsExplicitPartialFactoryOwnerUntilActualRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        using var output = new Vid1PlaybackTestStream(PartialOutputBytes);
        var partial = new Vid1PlaybackTestOwner(output) { FailuresRemaining = 2 };
        var primary = new InvalidDataException("Synthetic preparation failure.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] = partial;
        var source = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            calls++;
            if (calls == 1)
            {
                throw primary;
            }
            Assert.Equal(3, partial.DisposeAttempts);
            Assert.True(output.WasDisposed);
            return Task.FromResult<ISeekableAudioSource>(source);
        });
        var actual = await Assert.ThrowsAsync<InvalidDataException>(async () => await owner.EnsureTrackAsync("audio:0", token));
        Assert.Same(primary, actual);
        Assert.Same(owner, actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Same(partial.Failure, actual.Data["Vid1AudioTrackOwner.CleanupFailure"]);
        Assert.False(owner.IsReady);
        Assert.Null(owner.Current);
        Assert.Equal(1, calls);
        Assert.Same(partial.Failure, await Assert.ThrowsAsync<IOException>(async () => await owner.EnsureTrackAsync("audio:1", token)));
        Assert.Equal(1, calls);
        Assert.Same(source, await owner.EnsureTrackAsync("audio:1", token));
        Assert.Equal(2, calls);
    }

    /// <summary>Cancellation concurrent with an ordinary factory failure neither replaces that failure nor invents an owned source.</summary>
    [Fact]
    public async Task FactoryFailureKeepsIdentityWhenCallerAlsoCancels()
    {
        var token = TestContext.Current.CancellationToken;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var primary = new IOException("Synthetic factory I/O failure.");
        var source = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            calls++;
            if (calls == 1)
            {
                canceled.Cancel();
                throw primary;
            }
            return Task.FromResult<ISeekableAudioSource>(source);
        });
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(async () => await owner.EnsureTrackAsync("audio:0", canceled.Token)));
        Assert.False(primary.Data.Contains(StreamingMediaProcess.RetirementDataKey));
        Assert.False(owner.IsReady);
        Assert.Same(source, await owner.EnsureTrackAsync("audio:1", token));
        Assert.Equal(2, calls);
    }

    /// <summary>A returned source is owned before the final cancellation check, with failed cleanup retained for shutdown retry.</summary>
    [Fact]
    public async Task CanceledReturnedSourceNeverPublishesReadinessAndCleanupIsRetryable()
    {
        var token = TestContext.Current.CancellationToken;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var source = new Vid1ObservedAudioSource { DisposeFailuresRemaining = 1 };
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            canceled.Cancel();
            return Task.FromResult<ISeekableAudioSource>(source);
        });
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await owner.EnsureTrackAsync("audio:0", canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Same(owner, failure.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Same(source.DisposeFailure, failure.Data["Vid1AudioTrackOwner.CleanupFailure"]);
        Assert.False(owner.IsReady);
        Assert.Null(owner.CurrentTrackId);
        Assert.Equal(1, source.Disposals);
        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.Equal(2, source.Disposals);
    }

    /// <summary>Shutdown drains an in-flight factory and rejects its late result before returning successful retirement.</summary>
    [Fact]
    public async Task ShutdownDrainsPendingFactoryWithoutPublishingItsSource()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ISeekableAudioSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Vid1ObservedAudioSource();
        var owner = new Vid1AudioTrackOwner(Catalog, async (_, factoryToken) =>
        {
            entered.SetResult();
            return await release.Task.WaitAsync(factoryToken);
        });
        try
        {
            var pending = owner.EnsureTrackAsync("audio:0", token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var retirement = owner.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.False(owner.IsReady);
            release.SetResult(source);
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(5), token));
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(1, source.Disposals);
            Assert.Null(owner.Current);
        }
        finally
        {
            release.TrySetResult(source);
            await owner.DisposeAsync();
        }
    }

    /// <summary>Unexpected overlapping selection or clear requests cannot start another factory while a protected cursor is opening.</summary>
    [Fact]
    public async Task RejectsOverlappingTrackOperationsWithoutQueuingAnotherFactory()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ISeekableAudioSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Vid1ObservedAudioSource();
        var calls = 0;
        var owner = new Vid1AudioTrackOwner(Catalog, async (_, factoryToken) =>
        {
            calls++;
            entered.SetResult();
            return await release.Task.WaitAsync(factoryToken);
        });
        try
        {
            var pending = owner.EnsureTrackAsync("audio:0", token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await owner.EnsureTrackAsync("audio:1", token));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await owner.ClearAsync(token));
            Assert.Equal(1, calls);
            release.SetResult(source);
            Assert.Same(source, await pending.WaitAsync(TimeSpan.FromSeconds(5), token));
        }
        finally
        {
            release.TrySetResult(source);
            await owner.DisposeAsync();
        }
    }

    /// <summary>Clearing for video-only selection retires its source but permits later lazy selection of that same identity.</summary>
    [Fact]
    public async Task ClearRetiresAudioAndAllowsLaterLazyReopen()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var second = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            calls++;
            if (calls > 1)
            {
                Assert.Equal(1, first.Disposals);
            }
            return Task.FromResult<ISeekableAudioSource>(calls == 1 ? first : second);
        });
        await owner.EnsureTrackAsync("audio:0", token);
        await owner.ClearAsync(token);
        await owner.ClearAsync(token);
        Assert.False(owner.IsReady);
        Assert.Null(owner.Current);
        Assert.Null(owner.CurrentTrackId);
        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, calls);
        Assert.Same(second, await owner.EnsureTrackAsync("audio:0", token));
        Assert.Equal(2, calls);
    }

    /// <summary>A failed mute keeps the old retirement barrier until an explicit retry, without creating replacement decoders.</summary>
    [Fact]
    public async Task FailedClearBlocksReplacementUntilRetirementSucceeds()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource { DisposeFailuresRemaining = 2 };
        var second = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) =>
        {
            calls++;
            return Task.FromResult<ISeekableAudioSource>(calls == 1 ? first : second);
        });
        await owner.EnsureTrackAsync("audio:0", token);
        Assert.Same(first.DisposeFailure, await Assert.ThrowsAsync<IOException>(async () => await owner.ClearAsync(token)));
        Assert.False(owner.IsReady);
        Assert.Same(first.DisposeFailure, await Assert.ThrowsAsync<IOException>(async () => await owner.EnsureTrackAsync("audio:1", token)));
        Assert.Equal(1, calls);
        await owner.ClearAsync(token);
        Assert.Equal(3, first.Disposals);
        Assert.Same(second, await owner.EnsureTrackAsync("audio:1", token));
    }

    /// <summary>Failed final cleanup can be retried, while shutdown permanently rejects new track work.</summary>
    [Fact]
    public async Task DisposeRetriesUnfinishedSourceWithoutReopeningAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new Vid1ObservedAudioSource { DisposeFailuresRemaining = 1 };
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) => Task.FromResult<ISeekableAudioSource>(source));
        await owner.EnsureTrackAsync("audio:0", token);
        Assert.Same(source.DisposeFailure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.False(owner.IsReady);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await owner.EnsureTrackAsync("audio:1", token));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await owner.ClearAsync(token));
        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.Equal(2, source.Disposals);
    }

    /// <summary>An invalid null factory result cannot manufacture readiness or an ownership receipt.</summary>
    [Fact]
    public async Task RejectsNullFactorySourceWithoutInventingOwnership()
    {
        var token = TestContext.Current.CancellationToken;
        await using var owner = new Vid1AudioTrackOwner(Catalog, (_, _) => Task.FromResult<ISeekableAudioSource>(null!));
        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () => await owner.EnsureTrackAsync("audio:0", token));
        Assert.False(failure.Data.Contains(StreamingMediaProcess.RetirementDataKey));
        Assert.False(owner.IsReady);
        Assert.Null(owner.Current);
        Assert.Null(owner.CurrentTrackId);
    }
}
