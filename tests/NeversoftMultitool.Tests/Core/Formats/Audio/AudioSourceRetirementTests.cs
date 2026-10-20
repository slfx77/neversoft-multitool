using Slfx77.Multitool.Core.Playback;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks projection of actual failed input owners without releasing their borrowed source lease early.</summary>
public sealed class AudioSourceRetirementTests
{
    /// <summary>A raw Stream already retained in an asynchronous list is not wrapped into a second disposal identity.</summary>
    /// <returns>Completion after one initial failed close and exactly one successful retry before its borrowed lease.</returns>
    [Fact]
    public async Task ExecuteRetainsAsyncListCursorIdentityAcrossDuplicateStages()
    {
        var order = new List<string>();
        var cleanup = new IOException("Original cursor's first close failed.");
        using var cursor = new EncodedVideoTestCursor([7, 8, 9]) { FirstCleanupFailure = cleanup };
        using var source = new WavePassThroughTestSource("deduplicated.adx", () => cursor);
        var earlier = new AssetInputAsyncRetirementFixture("earlier", order);
        var lease = new AssetInputRetirementFixture("lease", order);
        IAsyncDisposable[] existing = [cursor, earlier];
        var primary = new InvalidDataException("Original operation failure.");
        primary.Data["AudioSourceInput.InputRetirement"] = existing;
        primary.Data["AudioSourceInput.SnapshotRetirement"] = cursor;

        var actual = Assert.Throws<InvalidDataException>(() => AudioSourceInput.Execute<int>(source, input =>
        {
            Assert.Equal(7, input.ReadByte());
            throw primary;
        }, TestContext.Current.CancellationToken));

        Assert.Same(primary, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Same(existing, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.Equal(1, cursor.DisposalAttempts);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        await RetireOrdinaryAttemptAsync(owner);

        Assert.Equal(2, cursor.DisposalAttempts);
        Assert.False(cursor.CanRead);
        Assert.Equal(1, earlier.Attempts);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal("earlier", order[0]);
        Assert.Equal("lease", order[1]);
        Assert.Equal(2, order.Count);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Ordinary Execute cleanup retains the exact failed cursor and completed result before a borrowed lease.</summary>
    /// <returns>Completion after one failed retry and successful ordered input retirement.</returns>
    [Fact]
    public async Task ExecuteCompletedResultRetainsCursorBeforeBorrowedLease()
    {
        var order = new List<string>();
        var cleanup = new IOException("Completed operation cursor is still busy.");
        using var cursor = new AudioRetirementTestStream([7, 8, 9])
        {
            CloseFailure = cleanup,
            CloseFailuresRemaining = 2,
            BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("completed.adx", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", order);
        var result = new object();

        var actual = Assert.Throws<IOException>(() => AudioSourceInput.Execute(source, input =>
        {
            Assert.Equal(7, input.ReadByte());
            return result;
        }, TestContext.Current.CancellationToken));

        Assert.Same(cleanup, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.Same(result, actual.Data["AudioSourceInput.OperationResult"]);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => RetireOrdinaryAttemptAsync(owner)));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await RetireOrdinaryAttemptAsync(owner);

        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal("lease", order[^1]);
        Assert.Equal(4, order.Count);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        Assert.Same(result, actual.Data["AudioSourceInput.OperationResult"]);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Execute appends failed cursor ownership without losing prior markers, cancellation or cleanup diagnostics.</summary>
    /// <param name="asynchronous">Whether an earlier retained prerequisite supports only asynchronous retirement.</param>
    /// <param name="canceled">Whether the unchanged primary is caller-token cancellation.</param>
    /// <returns>Completion after deduplicated earlier ownership, failed cursor retry and eventual lease release.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ExecutePreservesExistingOwnersAndOriginalFailure(bool asynchronous, bool canceled)
    {
        var order = new List<string>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var priorSync = new AssetInputRetirementFixture("prior", order);
        var priorAsync = new AssetInputAsyncRetirementFixture("prior", order);
        object prior = asynchronous ? priorAsync : priorSync;
        Exception primary = canceled ? new OperationCanceledException(cancellation.Token)
            : new InvalidDataException("Original operation failure.");
        primary.Data["AudioSourceInput.InputRetirement"] = prior;
        primary.Data["AudioSourceInput.SnapshotRetirement"] = prior;
        var cleanup = new IOException("Independent operation cursor cleanup failed.");
        using var cursor = new AudioRetirementTestStream([7, 8, 9])
        {
            CloseFailure = cleanup,
            CloseFailuresRemaining = 2,
            BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("failed.adx", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", order);

        var actual = Assert.ThrowsAny<Exception>(() => AudioSourceInput.Execute<int>(source, input =>
        {
            Assert.Equal(7, input.ReadByte());
            if (canceled)
            {
                cancellation.Cancel();
            }
            throw primary;
        }, cancellation.Token));

        Assert.Same(primary, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Same(prior, actual.Data["AudioSourceInput.SnapshotRetirement"]);
        Assert.False(actual.Data.Contains("AudioSourceInput.OperationResult"));
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => RetireOrdinaryAttemptAsync(owner)));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await RetireOrdinaryAttemptAsync(owner);

        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, asynchronous ? priorAsync.Attempts : priorSync.Attempts);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal("prior", order[1]);
        Assert.Equal("lease", order[^1]);
        Assert.Equal(5, order.Count);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        Assert.Same(primary, actual);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (canceled)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
    }

    /// <summary>Consumes one fresh Task-backed disposal wrapper per explicit retry of the same existing owner.</summary>
    /// <param name="owner">The ordered owner whose earlier failed attempt has already completed.</param>
    /// <returns>The task for this one attempt; no ValueTask instance is reused.</returns>
    private static Task RetireOrdinaryAttemptAsync(MediaInputOwner owner) => owner.DisposeAsync().AsTask();

    private static readonly string[] FailedCloseOrder = ["input", "input"];
    private static readonly string[] SuccessfulCloseOrder = ["input", "input", "input", "lease"];
    private static readonly string[] CaptureRetirementOrder = ["input", "input", "input", "temporary"];
    private static readonly string[] PreparationRetirementOrder = ["root-input", "nested-input", "snapshot", "temporary"];

    /// <summary>The process retry and pending drain precede the actual cursor and borrowed lease.</summary>
    private static readonly string[] _markedSourceRetirementOrder = ["process", "process", "drain", "input", "lease"];

    /// <summary>The original source failure retains process retries before its cursor can close.</summary>
    private static readonly string[] _restoredSourceRetirementOrder = ["process", "process", "input"];

    /// <summary>A marked operation retains its actual borrowed range or captured snapshot through failed and pending process retirement.</summary>
    /// <param name="forwardOnly">Whether the operation borrows a real completed snapshot instead of a source range.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedOperationRetainsCursorUntilProcessRetryAndDrainComplete(bool forwardOnly)
    {
        var order = new List<string>();
        var drainCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        var drain = new AssetInputAsyncRetirementFixture("drain", order, drainCompletion.Task);
        var lease = new AssetInputRetirementFixture("lease", order);
        using Stream cursor = forwardOnly
            ? new AudioPlaybackTestStream(3) { BeforeDispose = () => order.Add("input") }
            : new AudioRetirementTestStream([1, 2, 3]) { BeforeClose = () => order.Add("input") };
        using var source = new WavePassThroughTestSource("retained.adx", () => cursor);
        var expected = new IOException("Decoder retirement remains pending.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(new ExploreArchiveOwner(process), drain);
        Stream? operationInput = null;

        var actual = Assert.Throws<IOException>(() => AudioSourceInput.Execute<int>(source, input =>
        {
            operationInput = input;
            Assert.True(input.CanSeek);
            throw expected;
        }, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.NotNull(operationInput);
        Assert.True(cursor.CanRead);
        Assert.Empty(order);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(process.Failure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.True(cursor.CanRead);
        Assert.Equal(0, lease.Attempts);

        var pending = owner.DisposeAsync().AsTask();
        try
        {
            await drain.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
            Assert.True(cursor.CanRead);
            Assert.True(operationInput.ReadByte() >= 0);
            Assert.Equal(0, lease.Attempts);
        }
        finally
        {
            drainCompletion.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.False(cursor.CanRead);
        Assert.Throws<ObjectDisposedException>(() => operationInput.ReadByte());
        Assert.Equal(_markedSourceRetirementOrder, order);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
    }

    /// <summary>Restoring a swallowed original read error also retains the marked decoder's upstream owner.</summary>
    [Fact]
    public async Task OriginalSourceFailurePreservesMarkedOperationOwner()
    {
        var order = new List<string>();
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        var sourceFailure = new IOException("Original source read failed.");
        var operationFailure = new InvalidDataException("Decoder could not retire after its source failed.");
        operationFailure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(new ExploreArchiveOwner(process));
        using var cursor = new AudioRetirementTestStream([1, 2, 3])
        {
            ReadFailure = sourceFailure,
            BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("failed.adx", () => cursor);

        var actual = Assert.Throws<IOException>(() => AudioSourceInput.Execute<int>(source, input =>
        {
            Assert.Same(sourceFailure, Assert.Throws<IOException>(() => input.ReadByte()));
            throw operationFailure;
        }, TestContext.Current.CancellationToken));

        Assert.Same(sourceFailure, actual);
        Assert.Same(operationFailure, actual.Data["AudioSourceReadStream.FollowupFailure"]);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = retirement;
        Assert.Same(process.Failure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.False(cursor.Closed);
        await owner.DisposeAsync();

        Assert.True(cursor.Closed);
        Assert.Equal(_restoredSourceRetirementOrder, order);
        Assert.Same(operationFailure, actual.Data["AudioSourceReadStream.FollowupFailure"]);
    }

    /// <summary>A completed snapshot remains readable behind marked cancellation until its upstream owner retires successfully.</summary>
    [Fact]
    public async Task MarkedCancellationRetainsActualSnapshotAndOriginalToken()
    {
        var order = new List<string>();
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        using var cancellation = new CancellationTokenSource();
        using var input = new MemoryStream([7, 8, 9], writable: false);
        using var snapshot = SeekableInputSnapshot.Create(input, 3, TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var failure = new OperationCanceledException(cancellation.Token);
        failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(new ExploreArchiveOwner(process));

        AudioSourceInput.RetireSnapshot(snapshot, failure);

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(7, snapshot.Stream.ReadByte());
        Assert.Empty(order);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await using var owner = retirement;
        Assert.Same(process.Failure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.Equal(8, snapshot.Stream.ReadByte());
        await owner.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
        Assert.True(input.CanRead);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(2, process.Attempts);
    }

    /// <summary>An actual source-close failure retries its original cursor before the independent retained archive lease.</summary>
    [Fact]
    public async Task OriginalCursorRetryBlocksBorrowedLeaseUntilCloseSucceeds()
    {
        var order = new List<string>();
        using var archive = new ArchiveRetirementTestFileSystem();
        archive.OnDisposing = () => order.Add("lease");
        await using var borrowedSource = new ExploreArchiveSource(archive.ContainerPath, archive);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(borrowedSource, TestContext.Current.CancellationToken);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        await session.DisposeAsync();
        Assert.Equal(0, archive.Attempts);

        var closeFailure = new IOException("Original cursor is still busy.");
        using var cursor = new AudioRetirementTestStream([1, 2, 3])
        {
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 2,
            BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("owned.adx", () => cursor);
        var actual = Assert.Throws<IOException>(() =>
            AudioSourceInput.PrepareSnapshot(source, TestContext.Current.CancellationToken));
        Assert.Same(closeFailure, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, lease);

        var retryFailure = await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

        Assert.Same(closeFailure, retryFailure);
        Assert.False(cursor.Closed);
        Assert.Equal(0, archive.Attempts);
        Assert.Equal(FailedCloseOrder, order);
        await owner.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
        Assert.Equal(SuccessfulCloseOrder, order);
        Assert.False(source.Disposed);
    }

    /// <summary>Repeated markers across the original failure and its preparation failure keep one cached owner and one disposal.</summary>
    [Fact]
    public async Task CachedProjectionDeduplicatesOriginalResourceReferences()
    {
        using var resource = new ArchiveRetirementTestFileSystem();
        var preparationFailure = new IOException("Capture failed.");
        var failure = new IOException("Original source close failed.");
        failure.Data["AudioSourceInput.InputPreparationFailure"] = preparationFailure;
        foreach (var error in new[] { failure, preparationFailure })
        {
            error.Data["AudioSourceInput.InputRetirement"] = resource;
            error.Data["AudioSourceInput.SnapshotRetirement"] = resource;
            error.Data["SeekableInputSnapshot.InputRetirement"] = resource;
        }

        var first = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(first);
        Assert.Same(first, AudioSourceInput.GetRetirement(failure));
        Assert.Same(first, failure.Data[AudioSourceInput.RetirementDataKey]);
        Assert.Equal(0, resource.Attempts);
        await first.DisposeAsync();
        await first.DisposeAsync();

        Assert.Equal(1, resource.Attempts);
        Assert.Equal(1, resource.SuccessfulDisposals);
        Assert.Same(resource, failure.Data["AudioSourceInput.InputRetirement"]);
        Assert.Same(resource, preparationFailure.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.Same(preparationFailure, failure.Data["AudioSourceInput.InputPreparationFailure"]);
    }

    /// <summary>Known markers with incompatible values and unrelated metadata do not create a retirement marker.</summary>
    [Fact]
    public void FailureWithoutDisposableMarkersHasNoProjection()
    {
        var failure = new IOException("No retryable input exists.");
        failure.Data["AudioSourceInput.InputRetirement"] = "diagnostic only";
        failure.Data["AudioSourceInput.InputPreparationFailure"] = failure;
        failure.Data["unrelated"] = new object();
        var originalCount = failure.Data.Count;

        Assert.Null(AudioSourceInput.GetRetirement(failure));
        Assert.Null(AudioSourceInput.GetRetirement(failure));
        Assert.Equal(originalCount, failure.Data.Count);
        Assert.False(failure.Data.Contains(AudioSourceInput.RetirementDataKey));
    }

    /// <summary>A capture failure retained beneath an actual close failure keeps its known temporary owner behind the original cursor.</summary>
    [Fact]
    public async Task NestedCaptureRetirementWaitsForOriginalCursorRetry()
    {
        var order = new List<string>();
        using var temporary = new ArchiveRetirementTestFileSystem();
        temporary.OnDisposing = () => order.Add("temporary");
        var captureFailure = new IOException("Encoded capture failed.");
        captureFailure.Data["SeekableInputSnapshot.InputRetirement"] = temporary;
        var closeFailure = new IOException("Original cursor close failed.");
        using var cursor = new AudioRetirementTestStream([4, 5])
        {
            ReadFailure = captureFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 2,
            BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("failed.adx", () => cursor);
        var actual = Assert.Throws<IOException>(() =>
            AudioSourceInput.PrepareSnapshot(source, TestContext.Current.CancellationToken));
        Assert.Same(closeFailure, actual);
        Assert.Same(captureFailure, actual.Data["AudioSourceInput.InputPreparationFailure"]);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = retirement;

        Assert.Same(closeFailure,
            await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.Equal(0, temporary.Attempts);
        await owner.DisposeAsync();

        Assert.Equal(CaptureRetirementOrder, order);
        Assert.Equal(1, temporary.SuccessfulDisposals);
        Assert.Same(temporary, captureFailure.Data["SeekableInputSnapshot.InputRetirement"]);
    }

    /// <summary>Root and original-preparation input owners retire before any completed snapshot or failed capture temporary owner.</summary>
    [Fact]
    public async Task AllInputsPrecedeSnapshotAndTemporaryRetirement()
    {
        var order = new List<string>();
        using var rootInput = new ArchiveRetirementTestFileSystem();
        using var nestedInput = new ArchiveRetirementTestFileSystem();
        using var snapshot = new ArchiveRetirementTestFileSystem();
        using var temporary = new ArchiveRetirementTestFileSystem();
        rootInput.OnDisposing = () => order.Add("root-input");
        nestedInput.OnDisposing = () => order.Add("nested-input");
        snapshot.OnDisposing = () => order.Add("snapshot");
        temporary.OnDisposing = () => order.Add("temporary");
        var failure = new IOException("Original close failed.");
        var preparationFailure = new IOException("Input preparation failed.");
        failure.Data["AudioSourceInput.InputPreparationFailure"] = preparationFailure;
        failure.Data["AudioSourceInput.InputRetirement"] = rootInput;
        preparationFailure.Data["AudioSourceInput.InputRetirement"] = nestedInput;
        failure.Data["AudioSourceInput.SnapshotRetirement"] = snapshot;
        preparationFailure.Data["SeekableInputSnapshot.InputRetirement"] = temporary;
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);

        await retirement.DisposeAsync();

        Assert.Equal(PreparationRetirementOrder, order);
    }

    /// <summary>The synchronous adapter retires a real completed snapshot cursor while leaving its original input borrowed.</summary>
    [Fact]
    public async Task SnapshotMarkerRetiresActualSnapshotCursor()
    {
        using var input = new MemoryStream([7, 8, 9], writable: false);
        using var snapshot = SeekableInputSnapshot.Create(input, 3, TestContext.Current.CancellationToken);
        var failure = new IOException("Decoder failed before snapshot retirement.");
        failure.Data["AudioSourceInput.SnapshotRetirement"] = snapshot;
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        Assert.Equal(7, snapshot.Stream.ReadByte());

        await retirement.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
        Assert.True(input.CanRead);
        Assert.Same(snapshot, failure.Data["AudioSourceInput.SnapshotRetirement"]);
    }
    /// <summary>A normalized result or aggregate followup cannot discard declared prepared ownership from the original source failure.</summary>
    /// <param name="cancel">Whether the original failure carries the actual requested cancellation token.</param>
    /// <param name="aggregateFollowup">Whether a distinct operation aggregate carries the completed prepared owner.</param>
    /// <returns>Completion after prepared storage, the real source cursor and borrowed source retire explicitly.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PreparedStorageSurvivesOriginalFailureNormalization(bool cancel, bool aggregateFollowup)
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        using var requested = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception primary = cancel ? new OperationCanceledException("Original read was canceled.", requested.Token)
            : new IOException("Original read failed.");
        var producerFailure = new InvalidDataException("Prepared producer followup.");
        storage.Attach(aggregateFollowup ? producerFailure : primary);
        var operationFailure = new AggregateException("Operation normalization retained preparation.", primary, producerFailure);
        var closeFailure = new IOException("Original cursor cannot close on its first attempt.");
        using var cursor = new AudioRetirementTestStream([1, 2, 3])
        {
            ReadFailure = primary, CloseFailure = closeFailure, CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.adx", () => cursor);
        Task? cancellation = null;
        var actual = Record.Exception(() => AudioSourceInput.Execute<int>(source, input =>
        {
            Assert.Same(primary, Record.Exception(() => input.ReadByte()));
            if (cancel)
            {
                cancellation = requested.CancelAsync();
            }
            if (aggregateFollowup)
            {
                throw operationFailure;
            }
            return 17;
        }, requested.Token));
        if (cancellation is not null)
        {
            await cancellation;
        }
        Assert.Same(primary, actual);
        if (cancel)
        {
            Assert.Equal(requested.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
            Assert.True(requested.IsCancellationRequested);
        }
        if (aggregateFollowup)
        {
            Assert.IsAssignableFrom<IAsyncDisposable>(actual!.Data[PreparedMediaFile.RetirementDataKey]);
            Assert.Same(producerFailure, actual.Data["AudioSourceReadStream.FollowupFailure"]);
            Assert.False(actual.Data.Contains("AudioSourceInput.OperationResult"));
        }
        else
        {
            Assert.Equal(17, actual!.Data["AudioSourceInput.OperationResult"]);
        }
        Assert.False(cursor.Closed);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(source));
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.True(File.Exists(storage.ChildPath));
        Assert.False(source.Disposed);
        storage.Unblock();
        Assert.Same(closeFailure, await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
        await owner.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.True(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        await owner.DisposeAsync();
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Same(primary, actual);
    }

    /// <summary>The convenience capture path also retains its original cursor behind declared failed prepared storage.</summary>
    /// <param name="cancel">Whether the exact original read failure is requested cancellation.</param>
    /// <returns>Completion after actual snapshot capture fails and explicit ordered cleanup completes.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedStorageGatesFailedSnapshotCaptureInput(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        using var requested = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception primary = cancel ? new OperationCanceledException("Capture source was canceled.", requested.Token)
            : new IOException("Capture source failed.");
        storage.Attach(primary);
        Task? cancellation = null;
        using var cursor = new AudioPlaybackTestStream(3, maximumRead: 1);
        cursor.AfterRead = () =>
        {
            if (cancel)
            {
                cancellation = requested.CancelAsync();
            }
            throw primary;
        };
        using var source = new WavePassThroughTestSource("original.adx", () => cursor);
        var actual = Record.Exception(() => AudioSourceInput.PrepareSnapshot(source, requested.Token));
        if (cancellation is not null)
        {
            await cancellation;
        }
        Assert.Same(primary, actual);
        if (cancel)
        {
            Assert.Equal(requested.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
            Assert.True(requested.IsCancellationRequested);
        }
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual!);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(source));
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => owner.DisposeAsync().AsTask()));
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
        storage.Unblock();
        await owner.DisposeAsync();
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.True(cursor.IsDisposed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Existing process retirement remains ahead of failed prepared storage and the exact completed snapshot.</summary>
    /// <returns>Completion after process retry, blocked storage retry and final snapshot retirement in separate attempts.</returns>
    [Fact]
    public async Task ProcessPrecedesPreparedStorageAndSnapshotRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        var order = new List<string>();
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        var failure = new IOException("Process and prepared storage remain retained.");
        storage.Attach(failure);
        failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(new ExploreArchiveOwner(process));
        using var original = new MemoryStream([1, 2, 3], writable: false);
        using var snapshot = SeekableInputSnapshot.Create(original, 3, token);
        AudioSourceInput.RetireSnapshot(snapshot, failure);
        Assert.Empty(order);
        Assert.True(snapshot.Stream.CanRead);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await using var owner = retirement;
        Assert.Same(process.Failure, await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.True(snapshot.Stream.CanRead);
        Assert.Equal(1, process.Attempts);
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.True(snapshot.Stream.CanRead);
        Assert.Equal(2, process.Attempts);
        Assert.True(File.Exists(storage.ChildPath));
        storage.Unblock();
        await owner.DisposeAsync();
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
        Assert.True(original.CanRead);
        Assert.Equal(2, process.Attempts);
        await owner.DisposeAsync();
        Assert.Equal(2, process.Attempts);
    }

    /// <summary>Aggregate followup process and storage owners cannot disappear when the original source error is restored.</summary>
    /// <returns>Completion after deduplicated source/nested processes, failed storage and actual original inputs retire.</returns>
    [Fact]
    public async Task AggregateProcessAndPreparedOwnersSurviveOriginalSourceRestoration()
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        var order = new List<string>();
        var sourceProcess = new AssetInputAsyncRetirementFixture("source-process", order);
        var nestedProcess = new AssetInputRetirementFixture("nested-process", order, failures: 1);
        var primary = new IOException("Original source read failed.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] = sourceProcess;
        var producerFailure = new InvalidDataException("Nested prepared producer and process failed.");
        storage.Attach(producerFailure);
        producerFailure.Data[StreamingMediaProcess.RetirementDataKey] =
            new MediaInputOwner(new ExploreArchiveOwner(nestedProcess));
        var operationFailure = new AggregateException("Operation failure retained both dependencies.", primary, producerFailure);
        using var cursor = new AudioRetirementTestStream([1, 2, 3])
        {
            ReadFailure = primary, BeforeClose = () => order.Add("input")
        };
        using var source = new WavePassThroughTestSource("original.adx", () => cursor);
        var actual = Record.Exception(() => AudioSourceInput.Execute<int>(source, input =>
        {
            Assert.Same(primary, Record.Exception(() => input.ReadByte()));
            throw operationFailure;
        }, token));
        Assert.Same(primary, actual);
        Assert.Same(producerFailure, actual!.Data["AudioSourceReadStream.FollowupFailure"]);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[PreparedMediaFile.RetirementDataKey]);
        Assert.Empty(order);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(source));
        Assert.Same(nestedProcess.Failure, await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.Equal(1, sourceProcess.Attempts);
        Assert.Equal(1, nestedProcess.Attempts);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.Equal(1, sourceProcess.Attempts);
        Assert.Equal(2, nestedProcess.Attempts);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.True(File.Exists(storage.ChildPath));
        Assert.False(source.Disposed);
        storage.Unblock();
        await owner.DisposeAsync();
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.Equal(1, sourceProcess.Attempts);
        Assert.Equal(2, nestedProcess.Attempts);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(cursor.Closed);
        Assert.True(source.Disposed);
        Assert.Equal("input", order[^1]);
        Assert.Equal(4, order.Count);
        await owner.DisposeAsync();
        Assert.Equal(1, sourceProcess.Attempts);
        Assert.Equal(2, nestedProcess.Attempts);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Same(primary, actual);
    }

}
