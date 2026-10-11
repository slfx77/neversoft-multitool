using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks independently captured carved payloads without treating asset ordinals as stored byte ranges.</summary>
/// <param name="output">Receives bounded opening measurements without performance thresholds.</param>
public sealed class CarvedEntrySnapshotTests(ITestOutputHelper output)
{
    /// <summary>The independent expected bytes before the archive-owned payload changes.</summary>
    private static readonly byte[] OriginalPayload = [11, 12, 13, 14];

    /// <summary>The expected bytes captured after the archive-owned payload changes.</summary>
    private static readonly byte[] ChangedPayload = [77, 77, 77, 77];

    /// <summary>The caller-mutated clone, which must remain separate from the archive-owned payload.</summary>
    private static readonly byte[] MutatedClone = [99, 12, 13, 14];

    /// <summary>The expected bytes of the first same-name asset occurrence.</summary>
    private static readonly byte[] FirstOccurrence = [1, 2, 3];

    /// <summary>The expected bytes of the second same-name asset occurrence.</summary>
    private static readonly byte[] SecondOccurrence = [90, 91, 92];

    /// <summary>The actual transformed extent independent of deliberately incorrect entry declarations.</summary>
    private static readonly byte[] OrdinalPayload = [21, 22, 23, 24];

    /// <summary>The original source bytes that remain available after rejected opening cancellation.</summary>
    private static readonly byte[] CancellationPayload = [10, 20];

    /// <summary>The first-wins bytes forwarded by a path-only Explore reference.</summary>
    private static readonly byte[] FirstAdapterPayload = [31, 32, 33];

    /// <summary>The exact second-occurrence bytes forwarded by entry and qualified Explore adapters.</summary>
    private static readonly byte[] SecondAdapterPayload = [41, 42, 43];

    /// <summary>Array readers remain clones, old cursors retain captured bytes and new cursors see the current carved payload.</summary>
    /// <param name="type">The existing ROM family whose entries are transformation products.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public async Task SourceMutationSeparatesArrayResultsAndIndependentCursors(ArchiveAssetType type)
    {
        byte[] payload = [11, 12, 13, 14];
        var entry = Entry(0, payload.Length);
        using var archive = CreateArchive(type, [entry], [payload]);
        var array = archive.ReadEntry(entry);
        array[0] = 99;
        Assert.Equal(OriginalPayload, archive.ReadEntry(entry));
        await using var first = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        await using var second = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.IsType<SnapshotArchiveEntryStream>(first);
        Assert.IsType<SnapshotArchiveEntryStream>(second);
        Assert.True(first.CanRead);
        Assert.True(first.CanSeek);
        Assert.False(first.CanWrite);
        payload.AsSpan().Fill(77);
        await using var current = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.Equal(ChangedPayload, archive.ReadEntry(entry));
        Assert.Equal(MutatedClone, array);
        archive.Dispose();

        var actual = new byte[4];
        await second.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);

        Assert.Equal(OriginalPayload, actual);
        Assert.Equal(0, first.Position);
        Assert.Equal(11, first.ReadByte());
        await first.DisposeAsync();
        second.Position = 1;
        Assert.Equal(12, second.ReadByte());
        await current.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);
        Assert.Equal(ChangedPayload, actual);
    }

    /// <summary>Duplicate names retain exact ordinal selection while first-wins path and basename lookup remain unchanged.</summary>
    /// <param name="type">The original carved ROM family.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public void DuplicateNamesKeepTheSelectedAssetOrdinal(ArchiveAssetType type)
    {
        var firstEntry = Entry(0, 3);
        var secondEntry = Entry(1, 3);
        using var archive = CreateArchive(type, [firstEntry, secondEntry], [[1, 2, 3], [90, 91, 92]]);
        Assert.Same(firstEntry, archive.FindByPath(secondEntry.FullName));
        Assert.Same(firstEntry, archive.FindByName(secondEntry.Name));
        Assert.Equal(new[] { firstEntry, secondEntry }, archive.FindAllByName(secondEntry.Name));
        using var second = archive.OpenRead(secondEntry, TestContext.Current.CancellationToken);
        using var first = archive.OpenRead(firstEntry, TestContext.Current.CancellationToken);

        Assert.Equal(90, second.ReadByte());
        Assert.Equal(0, first.Position);
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(FirstOccurrence, archive.ReadEntry(firstEntry));
        Assert.Equal(SecondOccurrence, archive.ReadEntry(secondEntry));
    }

    /// <summary>The actual carved array determines stream extent even when unrelated size and compression declarations are wrong.</summary>
    /// <param name="type">The existing carved family.</param>
    /// <param name="declaredSize">A negative, empty or excessive declaration that the array API already ignores.</param>
    /// <param name="compressed">The declaration must not trigger another decoder for an already transformed payload.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64, -1L, false)]
    [InlineData(ArchiveAssetType.Gba, -1L, false)]
    [InlineData(ArchiveAssetType.N64, 0L, true)]
    [InlineData(ArchiveAssetType.Gba, 0L, true)]
    [InlineData(ArchiveAssetType.N64, long.MaxValue, true)]
    [InlineData(ArchiveAssetType.Gba, long.MaxValue, true)]
    public async Task ActualPayloadExtentIgnoresStoredRangeMetadata(ArchiveAssetType type, long declaredSize, bool compressed)
    {
        var entry = Entry(1, declaredSize);
        entry.IsCompressed = compressed;
        entry.CompressedSize = -123;
        using var archive = CreateArchive(type, [Entry(0, 1), entry], [[99], [21, 22, 23, 24]]);
        await using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var actual = new byte[4];

        await cursor.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);

        Assert.Equal(OrdinalPayload, actual);
        Assert.Equal(archive.ReadEntry(entry), actual);
        Assert.Equal(4, cursor.Length);
        Assert.Equal(4, cursor.Position);
        Assert.Equal(-1, cursor.ReadByte());
        Assert.Equal(declaredSize, entry.Size);
        Assert.Equal(-123, entry.CompressedSize);
        Assert.Equal(compressed, entry.IsCompressed);
    }

    /// <summary>Invalid asset ordinals preserve the exact existing array-reader diagnostic before preparing a snapshot.</summary>
    /// <param name="type">The carved ROM family.</param>
    /// <param name="ordinal">A negative, first unavailable or non-integer-sized asset-list index.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64, -1L)]
    [InlineData(ArchiveAssetType.Gba, -1L)]
    [InlineData(ArchiveAssetType.N64, 2L)]
    [InlineData(ArchiveAssetType.Gba, 2L)]
    [InlineData(ArchiveAssetType.N64, (long)int.MaxValue + 1)]
    [InlineData(ArchiveAssetType.Gba, (long)int.MaxValue + 1)]
    [InlineData(ArchiveAssetType.N64, long.MaxValue)]
    [InlineData(ArchiveAssetType.Gba, long.MaxValue)]
    public void InvalidOrdinalPreservesOriginalException(ArchiveAssetType type, long ordinal)
    {
        var entry = Entry(ordinal, 4);
        using var archive = CreateArchive(type, [entry], [[11], [22]]);
        var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        });

        Assert.Equal($"{archive.DisplayPath}::{entry.FullName}: entry index {ordinal} is outside the carved asset list.", actual.Message);
        Assert.Equal(expected.Message, actual.Message);
        Assert.Null(actual.InnerException);
    }

    /// <summary>Opening cancellation wins before an invalid ordinal and leaves a later source read usable.</summary>
    /// <param name="type">The original carved ROM family.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public async Task PreCanceledOpeningPreservesTokenAndSource(ArchiveAssetType type)
    {
        var good = Entry(0, 2);
        var bad = Entry(long.MaxValue, 2);
        using var archive = CreateArchive(type, [good, bad], [[10, 20]]);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(bad, canceled.Token);
        });

        Assert.Equal(canceled.Token, failure.CancellationToken);
        using var cursor = archive.OpenRead(good, TestContext.Current.CancellationToken);
        Assert.Equal(10, cursor.ReadByte());
        Assert.Equal(CancellationPayload, archive.ReadEntry(good));
    }

    /// <summary>Opening and individual read tokens stay independent, and cursor seeking, disposal and EOF preserve logical limits.</summary>
    /// <param name="type">The carved ROM family.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public async Task ReadCancellationAndCursorRetirementRemainIndependent(ArchiveAssetType type)
    {
        byte[] payload = [10, 20, 30];
        var entry = Entry(0, payload.Length);
        using var archive = CreateArchive(type, [entry], [payload]);
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var first = archive.OpenRead(entry, opening.Token);
        await using var second = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        await opening.CancelAsync();
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await readCancellation.CancelAsync();
        var buffer = new byte[1];

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            first.ReadAsync(buffer.AsMemory(), readCancellation.Token).AsTask());
        Assert.Equal(readCancellation.Token, failure.CancellationToken);
        failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            first.ReadAsync(buffer, 0, buffer.Length, readCancellation.Token));
        Assert.Equal(readCancellation.Token, failure.CancellationToken);
        Assert.Equal(0, first.Position);
        Assert.Equal(0, second.Position);
        Assert.Equal(1, await first.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken));
        Assert.Equal(10, buffer[0]);
        using var expected = new MemoryStream(payload, writable: false);
        Assert.Equal(expected.Seek(7, SeekOrigin.End), first.Seek(7, SeekOrigin.End));
        Assert.Equal(expected.ReadByte(), first.ReadByte());
        Assert.Equal(expected.Position, first.Position);
        first.Position = int.MaxValue;
        Assert.Equal(-1, first.ReadByte());
        Assert.Equal(int.MaxValue, first.Position);
        Assert.Throws<ArgumentOutOfRangeException>(() => first.Position = (long)int.MaxValue + 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => first.Position = -1);
        Assert.Throws<IOException>(() => first.Seek(-1, SeekOrigin.Begin));
        first.Position = 1;
        Assert.Equal(20, first.ReadByte());
        Assert.Throws<NotSupportedException>(() => first.WriteByte(1));
        Assert.Throws<NotSupportedException>(() => first.SetLength(1));
        await first.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());
        Assert.False(first.CanRead);
        Assert.False(first.CanSeek);
        Assert.Equal(10, second.ReadByte());
        second.Position = second.Length;
        Assert.Equal(0, await second.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken));
        Assert.Equal(3, second.Position);
    }

    /// <summary>Empty transformed assets keep zero extent even when their metadata claims compressed nonempty content.</summary>
    /// <param name="type">The carved ROM family.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public void EmptyPayloadKeepsReadOnlyEofBehavior(ArchiveAssetType type)
    {
        var entry = Entry(0, long.MaxValue);
        entry.IsCompressed = true;
        using var archive = CreateArchive(type, [entry], [Array.Empty<byte>()]);
        using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);

        Assert.Empty(archive.ReadEntry(entry));
        Assert.Equal(0, cursor.Length);
        Assert.Equal(-1, cursor.ReadByte());
        Assert.Equal(7, cursor.Seek(7, SeekOrigin.End));
        Assert.Equal(-1, cursor.ReadByte());
        Assert.Equal(7, cursor.Position);
    }

    /// <summary>Actual entry and Explore adapters forward exact occurrence snapshots under the existing single source owner and lease.</summary>
    /// <param name="type">The carved family registered with the legacy backend.</param>
    [Theory]
    [InlineData(ArchiveAssetType.N64)]
    [InlineData(ArchiveAssetType.Gba)]
    public async Task SourceAdaptersForwardSnapshotsWithoutAcquiringAnotherOwner(ArchiveAssetType type)
    {
        var one = Entry(0, 3);
        var two = Entry(1, 3);
        var archive = CreateArchive(type, [one, two], [[31, 32, 33], [41, 42, 43]]);
        var owner = new ExploreArchiveSource(archive.ContainerPath, archive);
        await using var session = new BrowserSession();
        var token = TestContext.Current.CancellationToken;
        await session.ReplaceAsync(owner, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = owner.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var selected = new ArchiveAssetSource(backend, two);
        var reference = owner.GetReference(selected);
        Assert.NotNull(reference.OccurrenceId);
        await using (var entryCursor = selected.OpenRead(token))
        await using (var exploreCursor = await owner.OpenReadAsync(reference, token))
        await using (var firstCursor = await owner.OpenReadAsync(new AssetReference(owner.Id, one.FullName), token))
        {
            Assert.IsType<SnapshotArchiveEntryStream>(entryCursor);
            Assert.IsType<SnapshotArchiveEntryStream>(exploreCursor);
            Assert.IsType<SnapshotArchiveEntryStream>(firstCursor);
            await session.ReplaceAsync(new FolderAssetSource(AppContext.BaseDirectory), token);
            Assert.True(lease.Snapshot.CancellationToken.IsCancellationRequested);
            var actual = new byte[3];
            await entryCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(SecondAdapterPayload, actual);
            await exploreCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(SecondAdapterPayload, actual);
            await firstCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(FirstAdapterPayload, actual);
            Assert.True(owner.Owns(selected));
        }

        Assert.True(owner.Owns(selected));
        Assert.Equal(SecondAdapterPayload, selected.ReadBytes());
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => owner.BorrowLegacyBackend());
    }

    /// <summary>Reports old clone-backed and snapshot opening costs with one eight-MiB resident payload and fixed-size verification.</summary>
    /// <remarks>No timing or allocation threshold is asserted. Private snapshot storage is retired by cursor disposal.</remarks>
    [Fact]
    public void EightMiBOpeningReportsOriginalAndSnapshotAllocations()
    {
        var warmEntry = Entry(0, 4);
        using (var warmArchive = CreateArchive(ArchiveAssetType.N64, [warmEntry], [[10, 20, 30, 40]]))
        using (var warmOriginal = new MemoryStream(warmArchive.ReadEntry(warmEntry), writable: false))
        using (var warmSnapshot = warmArchive.OpenRead(warmEntry, TestContext.Current.CancellationToken))
        {
            Assert.Equal(warmOriginal.ReadByte(), warmSnapshot.ReadByte());
        }

        const int extent = 8 * 1024 * 1024;
        var payload = new byte[extent];
        payload.AsSpan().Fill(0x5A);
        var entry = Entry(0, extent);
        using var archive = CreateArchive(ArchiveAssetType.N64, [entry], [payload]);
        _ = Stopwatch.GetTimestamp();
        _ = GC.GetAllocatedBytesForCurrentThread();
        var originalAllocationStart = GC.GetAllocatedBytesForCurrentThread();
        var originalTimeStart = Stopwatch.GetTimestamp();
        using var original = new MemoryStream(archive.ReadEntry(entry), writable: false);
        var originalTimeEnd = Stopwatch.GetTimestamp();
        var originalAllocation = GC.GetAllocatedBytesForCurrentThread() - originalAllocationStart;
        var snapshotAllocationStart = GC.GetAllocatedBytesForCurrentThread();
        var snapshotTimeStart = Stopwatch.GetTimestamp();
        using var snapshot = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var snapshotTimeEnd = Stopwatch.GetTimestamp();
        var snapshotAllocation = GC.GetAllocatedBytesForCurrentThread() - snapshotAllocationStart;

        var buffer = new byte[64 * 1024];
        foreach (var cursor in new[] { original, snapshot })
        {
            Assert.Equal((long)extent, cursor.Length);
            Assert.Equal(0, cursor.Position);
            var checkedBytes = 0;
            int read;
            while ((read = cursor.Read(buffer.AsSpan())) != 0)
            {
                Assert.True(checkedBytes <= payload.Length - read);
                Assert.True(payload.AsSpan(checkedBytes, read).SequenceEqual(buffer.AsSpan(0, read)));
                checkedBytes += read;
            }

            Assert.Equal(extent, checkedBytes);
            Assert.Equal((long)extent, cursor.Position);
        }

        output.WriteLine($"Carved 8 MiB entry: original={originalAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(originalTimeStart, originalTimeEnd).TotalMilliseconds:F3} ms opening; " +
            $"snapshot={snapshotAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(snapshotTimeStart, snapshotTimeEnd).TotalMilliseconds:F3} ms opening. " +
            "Measurements exclude payload allocation, fixed-buffer verification, disposal and output formatting.");
    }

    /// <summary>Creates the real carved backend over caller-owned arrays without a ROM file, extra owner or decode step.</summary>
    /// <param name="type">The existing N64 or GBA transformation family.</param>
    /// <param name="entries">The original mutable occurrence objects whose offsets are asset ordinals.</param>
    /// <param name="payloads">The resident transformation products, unchanged during each capture.</param>
    /// <returns>A filesystem owned by its test or transferred to exactly one Explore source.</returns>
    private static CarvedArchiveFileSystem CreateArchive(ArchiveAssetType type,
        IReadOnlyList<ArchiveEntry> entries, IReadOnlyList<byte[]> payloads)
        => new("fixture.rom", Path.Combine(AppContext.BaseDirectory, "fixture.rom"), type, entries, payloads);

    /// <summary>Creates one repeated-name declaration whose offset is an asset-list ordinal rather than a byte offset.</summary>
    /// <param name="ordinal">The exact carved asset index.</param>
    /// <param name="size">The existing metadata declaration, which does not bound a transformed payload.</param>
    /// <returns>The original occurrence used by lookup and both read APIs.</returns>
    private static ArchiveEntry Entry(long ordinal, long size)
        => new() { Directory = "assets", Name = "shared.bin", Offset = ordinal, Size = size, CompressedSize = size };
}
