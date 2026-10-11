using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>Checks failure projection at the existing audio and mesh ownership boundaries.</summary>
public sealed class AssetInputRetirementTests
{
    private static readonly string[] FailedCursorOrder = ["prepared", "cursor"];
    private static readonly string[] RetriedCursorOrder = ["prepared", "cursor", "cursor", "snapshot", "source"];
    private static readonly string[] NestedRetirementOrder =
        ["cursor", "cache", "aggregate-input", "nested-input", "temporary", "nested-temporary"];
    private static readonly string[] AudioRetirementOrder =
        ["root-input", "nested-input", "root-snapshot", "root-temporary", "nested-snapshot", "nested-temporary"];

    /// <summary>The already failed prepared owner is retried before any source prerequisite is released.</summary>
    private static readonly string[] _failedPreparedRetryOrder = ["prepared", "prepared"];

    /// <summary>A successful retry finishes the prepared owner before releasing its original source lease.</summary>
    private static readonly string[] _completedPreparedRetryOrder =
        ["prepared", "prepared", "prepared", "snapshot", "source"];

    /// <summary>An incomplete asynchronous owner has started without releasing its later snapshot.</summary>
    private static readonly string[] _pendingAsyncRetirementOrder = ["async-input"];

    /// <summary>The later snapshot and source lease are released only after asynchronous retirement completes.</summary>
    private static readonly string[] _completedAsyncRetirementOrder = ["async-input", "snapshot", "source"];

    /// <summary>Mixed marker graphs preserve stage order while admitting each synchronous or asynchronous reference once.</summary>
    private static readonly string[] _mixedRetirementOrder = ["sync-input", "async-input", "async-temporary"];

    /// <summary>A failed mesh cursor blocks snapshot and borrowed source retirement until an explicit retry succeeds.</summary>
    [Fact]
    public async Task MeshPrerequisitesRetireBeforeBorrowedSourceLeaseAndResumeAtFailure()
    {
        var order = new List<string>();
        var prepared = new AssetInputRetirementFixture("prepared", order);
        var cursor = new AssetInputRetirementFixture("cursor", order, failures: 1);
        var snapshot = new AssetInputRetirementFixture("snapshot", order);
        var source = new AssetInputRetirementFixture("source", order);
        await using var sourceOwner = new MediaInputOwner(new ExploreArchiveOwner(source));
        var sourceLease = sourceOwner.AcquireLease();
        await sourceOwner.DisposeAsync();
        var failure = new IOException("Mesh preparation failed.");
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = new List<IDisposable> { prepared, cursor };
        failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        var prerequisites = DdxCompanionTextureCache.GetRetirement(failure);
        Assert.NotNull(prerequisites);
        Assert.Empty(order);
        await using var owner = new MediaInputOwner(prerequisites, sourceLease);

        var actual = await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

        Assert.Same(cursor.Failure, actual);
        Assert.Equal(FailedCursorOrder, order);
        Assert.Equal(0, snapshot.Attempts);
        Assert.Equal(0, source.Attempts);
        await owner.DisposeAsync();
        await owner.DisposeAsync();

        Assert.Equal(RetriedCursorOrder, order);
        Assert.Equal(1, prepared.Attempts);
        Assert.Equal(2, cursor.Attempts);
        Assert.Equal(1, cursor.SuccessfulDisposals);
        Assert.Equal(1, snapshot.Attempts);
        Assert.Equal(1, source.Attempts);
    }

    /// <summary>Nested lists, aggregate children and cyclic preparation links retain each resource once without lookup disposal.</summary>
    [Fact]
    public async Task MeshProjectionCachesNestedFailureGraphAndDeduplicatesResourceReferences()
    {
        var order = new List<string>();
        var cursor = new AssetInputRetirementFixture("cursor", order);
        var cache = new AssetInputRetirementFixture("cache", order);
        var aggregateInput = new AssetInputRetirementFixture("aggregate-input", order);
        var nestedInput = new AssetInputRetirementFixture("nested-input", order);
        var temporary = new AssetInputRetirementFixture("temporary", order);
        var nestedTemporary = new AssetInputRetirementFixture("nested-temporary", order);
        var ignored = new AssetInputRetirementFixture("unrelated", order);
        var child = new IOException("Nested input failed.");
        var sibling = new IOException("Capture failed.");
        var preparation = new AggregateException(child, child, sibling);
        var failure = new IOException("Original cursor close failed.");
        var inputs = new List<IDisposable> { cursor, cache };
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = inputs;
        failure.Data["DdxCompanionTextureCache.InputPreparationFailure"] = preparation;
        preparation.Data["DdxCompanionTextureCache.InputRetirement"] = new List<IDisposable> { aggregateInput, cursor };
        child.Data["DdxCompanionTextureCache.InputRetirement"] = nestedInput;
        sibling.Data["DdxCompanionTextureCache.InputPreparationFailure"] = failure;
        failure.Data["SeekableInputSnapshot.InputRetirement"] = temporary;
        preparation.Data["SeekableInputSnapshot.InputRetirement"] = nestedTemporary;
        child.Data["SeekableInputSnapshot.InputRetirement"] = cache;
        sibling.Data["SeekableInputSnapshot.InputRetirement"] = nestedTemporary;
        failure.Data["unrelated"] = ignored;

        var first = DdxCompanionTextureCache.GetRetirement(failure);

        Assert.NotNull(first);
        Assert.Same(first, DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Same(first, failure.Data[DdxCompanionTextureCache.RetirementDataKey]);
        Assert.Empty(order);
        await first.DisposeAsync();
        await first.DisposeAsync();

        Assert.Equal(NestedRetirementOrder, order);
        Assert.Equal(1, cursor.Attempts);
        Assert.Equal(1, cache.Attempts);
        Assert.Equal(1, nestedTemporary.Attempts);
        Assert.Equal(0, ignored.Attempts);
        Assert.Same(inputs, failure.Data["DdxCompanionTextureCache.InputRetirement"]);
        Assert.Same(preparation, failure.Data["DdxCompanionTextureCache.InputPreparationFailure"]);
        Assert.Same(failure, sibling.Data["DdxCompanionTextureCache.InputPreparationFailure"]);
    }

    /// <summary>The common implementation preserves audio's input-first and per-failure snapshot-then-temporary order.</summary>
    [Fact]
    public async Task AudioProjectionRetainsItsOriginalStageOrderAndCacheKey()
    {
        var order = new List<string>();
        var failure = new IOException("Original cursor close failed.");
        var preparation = new IOException("Snapshot preparation failed.");
        failure.Data["AudioSourceInput.InputPreparationFailure"] = preparation;
        failure.Data["AudioSourceInput.InputRetirement"] = new AssetInputRetirementFixture("root-input", order);
        preparation.Data["AudioSourceInput.InputRetirement"] = new AssetInputRetirementFixture("nested-input", order);
        failure.Data["AudioSourceInput.SnapshotRetirement"] = new AssetInputRetirementFixture("root-snapshot", order);
        failure.Data["SeekableInputSnapshot.InputRetirement"] = new AssetInputRetirementFixture("root-temporary", order);
        preparation.Data["AudioSourceInput.SnapshotRetirement"] = new AssetInputRetirementFixture("nested-snapshot", order);
        preparation.Data["SeekableInputSnapshot.InputRetirement"] = new AssetInputRetirementFixture("nested-temporary", order);

        var retirement = AudioSourceInput.GetRetirement(failure);

        Assert.NotNull(retirement);
        Assert.Same(retirement, failure.Data[AudioSourceInput.RetirementDataKey]);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(failure));
        Assert.Empty(order);
        await retirement.DisposeAsync();

        Assert.Equal(AudioRetirementOrder, order);
    }

    /// <summary>Ordinary inner exceptions, unrelated metadata and incompatible known values cannot introduce an owner.</summary>
    [Fact]
    public void IncompatibleOrUnrelatedMarkersDoNotCreateRetirement()
    {
        var order = new List<string>();
        var unrelated = new AssetInputRetirementFixture("unrelated", order);
        var inner = new IOException("Not a known preparation link.");
        inner.Data["DdxCompanionTextureCache.InputRetirement"] = unrelated;
        var failure = new IOException("No failed owned input exists.", inner);
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = "diagnostic only";
        failure.Data["SeekableInputSnapshot.InputRetirement"] = 42;
        failure.Data["DdxCompanionTextureCache.InputPreparationFailure"] = failure;
        failure.Data["unrelated"] = unrelated;
        var originalCount = failure.Data.Count;

        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Equal(originalCount, failure.Data.Count);
        Assert.False(failure.Data.Contains(DdxCompanionTextureCache.RetirementDataKey));
        Assert.Empty(order);
    }

    /// <summary>Mesh projection closes an actual completed Shared snapshot while its original input remains borrowed.</summary>
    [Fact]
    public async Task MeshSnapshotMarkerRetiresActualCursorWithoutClosingBorrowedInput()
    {
        using var input = new MemoryStream([7, 8, 9], writable: false);
        using var snapshot = SeekableInputSnapshot.Create(input, 3, TestContext.Current.CancellationToken);
        var failure = new IOException("Material preparation failed before input retirement.");
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = new List<IDisposable> { snapshot };
        failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        var retirement = DdxCompanionTextureCache.GetRetirement(failure);
        Assert.NotNull(retirement);
        Assert.Equal(7, snapshot.Stream.ReadByte());

        await retirement.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
        Assert.True(input.CanRead);
        Assert.Same(snapshot, failure.Data["SeekableInputSnapshot.InputRetirement"]);
    }

    /// <summary>An actual mobile prepared-input owner remains discoverable and blocks its source lease through a failed retry.</summary>
    [Fact]
    public async Task AudioProjectionRetainsFailedMediaInputOwnerBeforeBorrowedSourceLease()
    {
        var order = new List<string>();
        var prepared = new AssetInputRetirementFixture("prepared", order, failures: 2);
        var snapshot = new AssetInputRetirementFixture("snapshot", order);
        var source = new AssetInputRetirementFixture("source", order);
        await using var sourceOwner = new MediaInputOwner(new ExploreArchiveOwner(source));
        var sourceLease = sourceOwner.AcquireLease();
        await sourceOwner.DisposeAsync();
        await using var preparedOwner = new MediaInputOwner(
            new ExploreArchiveOwner(prepared), new ExploreArchiveOwner(snapshot));
        var failure = await Assert.ThrowsAsync<IOException>(async () => await preparedOwner.DisposeAsync());
        failure.Data["SeekableInputSnapshot.InputRetirement"] = preparedOwner;

        var retirement = AudioSourceInput.GetRetirement(failure);

        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(failure));
        Assert.Same(retirement, failure.Data[AudioSourceInput.RetirementDataKey]);
        Assert.Same(preparedOwner, failure.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.Equal(1, prepared.Attempts);
        Assert.Equal(0, snapshot.Attempts);
        Assert.Equal(0, source.Attempts);
        await using var owner = new MediaInputOwner(retirement, sourceLease);

        var retriedFailure = await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

        Assert.Same(failure, retriedFailure);
        Assert.Equal(_failedPreparedRetryOrder, order);
        Assert.Equal(0, snapshot.Attempts);
        Assert.Equal(0, source.Attempts);
        await owner.DisposeAsync();
        await owner.DisposeAsync();

        Assert.Equal(_completedPreparedRetryOrder, order);
        Assert.Equal(3, prepared.Attempts);
        Assert.Equal(1, prepared.SuccessfulDisposals);
        Assert.Equal(1, snapshot.Attempts);
        Assert.Equal(1, source.Attempts);
    }

    /// <summary>A pending asynchronous marker prevents its later snapshot and source lease from retiring until it completes.</summary>
    [Fact]
    public async Task AudioProjectionAwaitsAsyncMarkerBeforeLaterSnapshot()
    {
        var order = new List<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new AssetInputAsyncRetirementFixture("async-input", order, completion: release.Task);
        var snapshot = new AssetInputRetirementFixture("snapshot", order);
        var source = new AssetInputRetirementFixture("source", order);
        await using var sourceOwner = new MediaInputOwner(new ExploreArchiveOwner(source));
        var sourceLease = sourceOwner.AcquireLease();
        await sourceOwner.DisposeAsync();
        var failure = new IOException("The asynchronous input is still draining.");
        failure.Data["AudioSourceInput.InputRetirement"] = input;
        failure.Data["AudioSourceInput.SnapshotRetirement"] = snapshot;
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        Assert.Empty(order);
        await using var owner = new MediaInputOwner(retirement, sourceLease);
        var attempt = owner.DisposeAsync().AsTask();

        try
        {
            await input.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.False(attempt.IsCompleted);
            Assert.Equal(_pendingAsyncRetirementOrder, order);
            Assert.Equal(0, input.SuccessfulDisposals);
            Assert.Equal(0, snapshot.Attempts);
            Assert.Equal(0, source.Attempts);
            release.TrySetResult();
            await attempt.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(_completedAsyncRetirementOrder, order);
            Assert.Equal(1, input.Attempts);
            Assert.Equal(1, input.SuccessfulDisposals);
            Assert.Equal(1, snapshot.Attempts);
            Assert.Equal(1, source.Attempts);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    /// <summary>Async singles and lists coexist with sync markers, cached lookups and cyclic failure graphs without double release.</summary>
    [Fact]
    public async Task AudioProjectionCachesMixedMarkersAndDeduplicatesAcrossStages()
    {
        var order = new List<string>();
        var input = new AssetInputRetirementFixture("sync-input", order);
        var asyncInput = new AssetInputAsyncRetirementFixture("async-input", order);
        var temporary = new AssetInputAsyncRetirementFixture("async-temporary", order);
        var child = new IOException("Nested input retirement failed.");
        var preparation = new AggregateException(child, child);
        var failure = new IOException("Original input retirement failed.");
        var synchronous = new List<IDisposable> { input };
        var asynchronous = new List<IAsyncDisposable> { asyncInput };
        failure.Data["AudioSourceInput.InputRetirement"] = synchronous;
        failure.Data["AudioSourceInput.InputPreparationFailure"] = preparation;
        preparation.Data["AudioSourceInput.InputRetirement"] = asynchronous;
        child.Data["AudioSourceInput.InputRetirement"] = asyncInput;
        child.Data["AudioSourceInput.InputPreparationFailure"] = failure;
        failure.Data["AudioSourceInput.SnapshotRetirement"] = input;
        failure.Data["SeekableInputSnapshot.InputRetirement"] = temporary;
        preparation.Data["AudioSourceInput.SnapshotRetirement"] = asyncInput;
        preparation.Data["SeekableInputSnapshot.InputRetirement"] =
            new List<IAsyncDisposable> { temporary, asyncInput };
        child.Data["AudioSourceInput.SnapshotRetirement"] = synchronous;
        child.Data["SeekableInputSnapshot.InputRetirement"] = temporary;

        var retirement = AudioSourceInput.GetRetirement(failure);

        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(failure));
        Assert.Same(retirement, failure.Data[AudioSourceInput.RetirementDataKey]);
        Assert.Empty(order);
        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        Assert.Equal(_mixedRetirementOrder, order);
        Assert.Equal(1, input.Attempts);
        Assert.Equal(1, asyncInput.Attempts);
        Assert.Equal(1, temporary.Attempts);
        Assert.Same(synchronous, failure.Data["AudioSourceInput.InputRetirement"]);
        Assert.Same(asynchronous, preparation.Data["AudioSourceInput.InputRetirement"]);
        Assert.Same(failure, child.Data["AudioSourceInput.InputPreparationFailure"]);
    }
}
