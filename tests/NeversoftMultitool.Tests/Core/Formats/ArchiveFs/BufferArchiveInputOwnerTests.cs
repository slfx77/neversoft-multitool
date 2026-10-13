using System.Reflection;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks optional physical-input retirement, reload prerequisites and the existing borrowed-buffer lifetime.</summary>
public sealed class BufferArchiveInputOwnerTests
{
    private static readonly string[] RetriedSourceOrder = ["source", "source"];
    private static readonly string[] RetriedPrerequisiteOrder = ["pending", "pending", "source"];
    private static readonly string[] SourceOrder = ["source"];

    /// <summary>A transferred owner retries its same cleanup failure while array and stream admission stay closed.</summary>
    [Fact]
    public void SourceRetirementFailureKeepsCleanupRetryableAndReadsClosed()
    {
        byte[] data = [11, 12, 13];
        var entry = Entry();
        var order = new List<string>();
        var source = new AssetInputRetirementFixture("source", order, failures: 1);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(source));
        using var archive = CreateArchive(data, [entry], () => data, owner);
        Assert.Equal(data, archive.ReadEntry(entry));

        Assert.Same(source.Failure, Assert.Throws<IOException>(archive.Dispose));

        Assert.Equal(1, source.Attempts);
        Assert.Equal(0, source.SuccessfulDisposals);
        AssertReadAdmissionClosed(archive, entry, TestContext.Current.CancellationToken);
        archive.Dispose();
        archive.Dispose();
        Assert.Equal(2, source.Attempts);
        Assert.Equal(1, source.SuccessfulDisposals);
        Assert.Equal(RetriedSourceOrder, order);
        AssertReadAdmissionClosed(archive, entry, TestContext.Current.CancellationToken);
    }

    /// <summary>Primary and PAB failures preserve recognized owners once across distinct failures and repeated reads.</summary>
    [Fact]
    public void MarkedReloadFailuresDeduplicatePrerequisiteBeforeSourceRetirement()
    {
        byte[] data = [11, 12, 13];
        byte[] companion = [21, 22, 23];
        var resident = Entry();
        var companionEntry = Entry(inCompanion: true);
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("pending", order, failures: 1);
        var source = new AssetInputRetirementFixture("source", order);
        var primaryFailure = new IOException("The original captured primary reload failed.");
        var companionFailure = new InvalidDataException("The original captured PAB reload failed.");
        primaryFailure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        companionFailure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        var primaryReloads = 0;
        var companionReloads = 0;
        var owner = new MediaInputOwner(new ExploreArchiveOwner(source));
        using var archive = CreateArchive(data, [resident, companionEntry], () =>
        {
            primaryReloads++;
            return primaryReloads == 2 ? data : throw primaryFailure;
        }, owner, companion, () =>
        {
            companionReloads++;
            throw companionFailure;
        });
        EvictBuffer(archive, "_buffer");
        EvictBuffer(archive, "_companion");

        Assert.Same(primaryFailure, Assert.Throws<IOException>(() => archive.ReadEntry(resident)));
        Assert.Same(companionFailure, Assert.Throws<InvalidDataException>(() => archive.ReadEntry(companionEntry)));
        EvictBuffer(archive, "_buffer");
        Assert.Same(primaryFailure, Assert.Throws<IOException>(() => archive.ReadEntry(resident)));

        Assert.Equal(3, primaryReloads);
        Assert.Equal(1, companionReloads);
        Assert.Equal(0, prerequisite.Attempts);
        Assert.Equal(0, source.Attempts);
        Assert.Same(prerequisite, primaryFailure.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Same(prerequisite, companionFailure.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Same(prerequisite.Failure, Assert.Throws<IOException>(archive.Dispose));
        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(0, source.Attempts);
        AssertReadAdmissionClosed(archive, resident, TestContext.Current.CancellationToken);

        archive.Dispose();
        archive.Dispose();

        Assert.Equal(RetriedPrerequisiteOrder, order);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.Equal(1, source.Attempts);
        Assert.Equal(1, source.SuccessfulDisposals);
    }

    /// <summary>Unrecognized exception metadata remains diagnostic and cannot add an input-retirement prerequisite.</summary>
    [Fact]
    public void UnrelatedReloadMarkerDoesNotRetireItsResource()
    {
        byte[] data = [11, 12, 13];
        var entry = Entry();
        var order = new List<string>();
        var unrelated = new AssetInputRetirementFixture("unrelated", order);
        var source = new AssetInputRetirementFixture("source", order);
        var failure = new IOException("A reload failed with unrelated diagnostics.");
        failure.Data["unrelated-input"] = unrelated;
        var owner = new MediaInputOwner(new ExploreArchiveOwner(source));
        using var archive = CreateArchive(data, [entry], () => throw failure, owner);
        EvictBuffer(archive, "_buffer");

        Assert.Same(failure, Assert.Throws<IOException>(() => archive.ReadEntry(entry)));
        archive.Dispose();

        Assert.Equal(0, unrelated.Attempts);
        Assert.Equal(1, source.Attempts);
        Assert.Equal(SourceOrder, order);
        Assert.Same(unrelated, failure.Data["unrelated-input"]);
        AssertReadAdmissionClosed(archive, entry, TestContext.Current.CancellationToken);
    }

    /// <summary>A pending asynchronous owner permits read rejection outside the buffer lock and one shared disposal attempt.</summary>
    [Fact]
    public async Task PendingRetirementClosesReadAdmissionAndOverlappingDisposalsShareAttempt()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] data = [11, 12, 13];
        var entry = Entry();
        var order = new List<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new AssetInputAsyncRetirementFixture("source", order, release.Task);
        var owner = new MediaInputOwner(source);
        using var archive = CreateArchive(data, [entry], () => data, owner);
        var first = Task.Run(archive.Dispose, token);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? second = null;
        try
        {
            await source.Started.WaitAsync(TimeSpan.FromSeconds(10), token);
            AssertReadAdmissionClosed(archive, entry, token);
            second = Task.Run(() =>
            {
                secondStarted.TrySetResult();
                archive.Dispose();
            }, token);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Equal(1, source.Attempts);
            Assert.Equal(0, source.SuccessfulDisposals);

            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10), token);

            Assert.Equal(1, source.Attempts);
            Assert.Equal(1, source.SuccessfulDisposals);
            Assert.Equal(SourceOrder, order);
            AssertReadAdmissionClosed(archive, entry, token);
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(10), token);
            if (second is not null)
            {
                await second.WaitAsync(TimeSpan.FromSeconds(10), token);
            }
        }
    }

    /// <summary>Omitting the owner preserves existing borrowed buffers and reloads after the archive's no-op disposal.</summary>
    [Fact]
    public async Task BorrowedBufferRemainsReadableAndReloadableAfterExistingDisposal()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] data = [11, 12, 13];
        var entry = Entry();
        var reloads = 0;
        using var archive = CreateArchive(data, [entry], () =>
        {
            reloads++;
            return data;
        });
        archive.Dispose();
        EvictBuffer(archive, "_buffer");

        Assert.Equal(data, archive.ReadEntry(entry));
        await using var input = archive.OpenRead(entry, token);
        var bytes = new byte[data.Length];
        await input.ReadExactlyAsync(bytes, token);

        Assert.Equal(data, bytes);
        Assert.Equal(1, reloads);
    }

    /// <summary>Builds the real buffered backend with only bounded synthetic bytes and optional transferred ownership.</summary>
    /// <param name="data">The tiny original primary coordinate space.</param>
    /// <param name="entries">The exact independently chosen stored ranges.</param>
    /// <param name="reload">The test-controlled primary reload.</param>
    /// <param name="inputOwner">The transferred original input owner, or null for the existing borrowed behavior.</param>
    /// <param name="companion">Optional tiny PAB coordinate bytes.</param>
    /// <param name="reloadCompanion">The test-controlled PAB reload.</param>
    /// <returns>The actual optional-owner backend without a fabricated parent filesystem.</returns>
    private static BufferArchiveFileSystem CreateArchive(byte[] data, IReadOnlyList<ArchiveEntry> entries,
        Func<byte[]> reload, MediaInputOwner? inputOwner = null, byte[]? companion = null,
        Func<byte[]>? reloadCompanion = null)
        => new(data, "synthetic.pak", "synthetic.pak", ArchiveAssetType.Pak, 0, entries, null,
            reload, companion, reloadCompanion, inputOwner);

    /// <summary>Defines one exact raw range using the existing explicit PAB residency rule.</summary>
    /// <param name="inCompanion">Whether the range resolves from PAB offset zero instead of the primary.</param>
    /// <returns>The original occurrence read without a name lookup.</returns>
    private static ArchiveEntry Entry(bool inCompanion = false)
        => new() { Name = "payload.bin", Offset = 0, Size = 3, InCompanion = inCompanion };

    /// <summary>Forces the existing weak-buffer reload path without depending on garbage-collection timing.</summary>
    /// <param name="archive">The actual backend whose weak cache is being evicted.</param>
    /// <param name="fieldName">Its known primary or companion weak-reference field.</param>
    private static void EvictBuffer(BufferArchiveFileSystem archive, string fieldName)
        => Assert.IsType<WeakReference<byte[]>>(typeof(BufferArchiveFileSystem)
            .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(archive)).SetTarget(null!);

    /// <summary>Checks both read entry points after transferred-source retirement begins.</summary>
    /// <param name="archive">The retiring owner-backed backend.</param>
    /// <param name="entry">The original table occurrence.</param>
    /// <param name="token">The test cancellation token for opening a cursor.</param>
    private static void AssertReadAdmissionClosed(BufferArchiveFileSystem archive, ArchiveEntry entry,
        CancellationToken token)
    {
        Assert.Throws<ObjectDisposedException>(() => archive.ReadEntry(entry));
        Assert.Throws<ObjectDisposedException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, token);
        });
    }
}
