using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks projection of actual failed input owners without releasing their borrowed source lease early.</summary>
public sealed class AudioSourceRetirementTests
{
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
}
