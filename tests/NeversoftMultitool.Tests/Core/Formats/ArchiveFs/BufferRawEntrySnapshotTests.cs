using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks raw buffered entry snapshots without changing array readers or archive interpretation.</summary>
/// <param name="output">Receives bounded allocation and opening-time observations without performance gates.</param>
public sealed class BufferRawEntrySnapshotTests(ITestOutputHelper output)
{
    /// <summary>Raw and overloaded flags retain independent bytes after the original carrier changes.</summary>
    /// <param name="type">The archive's existing type-scoped stored-size interpretation.</param>
    /// <param name="flag">The original overloaded compression flag, without inventing a codec.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Pre, false)]
    [InlineData(ArchiveAssetType.Pkr, false)]
    [InlineData(ArchiveAssetType.Pak, true)]
    [InlineData(ArchiveAssetType.Wad, true)]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    public async Task RawCursorCapturesIndependentBytesWithoutChangingArrayReader(ArchiveAssetType type, bool flag)
    {
        byte[] carrier = [0xA1, 11, 12, 13, 14, 0xA2];
        var entry = Entry(1, 4, flag);
        using var archive = CreateArchive(carrier, type, [entry]);
        var arrayResult = archive.ReadEntry(entry);
        arrayResult[0] = 0;
        Assert.Equal(new byte[] { 11, 12, 13, 14 }, archive.ReadEntry(entry));
        await using var first = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        await using var second = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.IsType<SnapshotArchiveEntryStream>(first);
        Assert.Equal(0, first.Position);
        Assert.Equal(4, first.Length);
        Assert.True(first.CanRead);
        Assert.True(first.CanSeek);
        Assert.False(first.CanWrite);

        carrier.AsSpan(1, 4).Fill(99);
        archive.Dispose();
        var actual = new byte[4];
        await second.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 11, 12, 13, 14 }, actual);
        Assert.Equal(0, first.Position);
        Assert.Equal(11, first.ReadByte());
        await first.DisposeAsync();
        second.Position = 1;
        Assert.Equal(12, second.ReadByte());
        Assert.Equal(new byte[] { 0xA1, 99, 99, 99, 99, 0xA2 }, carrier);
    }

    /// <summary>Same-name occurrences keep their own offsets while existing basename lookup stays first-wins.</summary>
    [Fact]
    public void DuplicateNamesDoNotChangeOccurrenceSelection()
    {
        byte[] carrier = [1, 2, 3, 90, 91, 92];
        var firstEntry = Entry(0, 3);
        var secondEntry = Entry(3, 3);
        using var archive = CreateArchive(carrier, ArchiveAssetType.Pak, [firstEntry, secondEntry]);
        Assert.Same(firstEntry, archive.FindByName("shared.bin"));
        using var second = archive.OpenRead(secondEntry, TestContext.Current.CancellationToken);
        using var first = archive.OpenRead(firstEntry, TestContext.Current.CancellationToken);

        Assert.Equal(90, second.ReadByte());
        Assert.Equal(0, first.Position);
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(new byte[] { 1, 2, 3 }, archive.ReadEntry(firstEntry));
        Assert.Equal(new byte[] { 90, 91, 92 }, archive.ReadEntry(secondEntry));
    }

    /// <summary>Explicit PAB placement wins even inside the PAK range; concatenated offsets retain their fallback rule.</summary>
    /// <param name="explicitPlacement">Whether the original entry declares companion residency.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PakCompanionPrecedenceRemainsExact(bool explicitPlacement)
    {
        byte[] primary = [1, 2, 3, 4];
        byte[] companion = [10, 20, 30, 40, 50];
        var entry = Entry(explicitPlacement ? 1 : primary.Length + 1, 2, flag: true);
        entry.InCompanion = explicitPlacement;
        using var archive = CreateArchive(primary, ArchiveAssetType.Pak, [entry], companion);
        using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        companion.AsSpan().Clear();
        primary.AsSpan().Clear();

        Assert.Equal(20, cursor.ReadByte());
        Assert.Equal(30, cursor.ReadByte());
        Assert.Equal(-1, cursor.ReadByte());
    }

    /// <summary>The same existing range, companion and integer-size rejection occurs before snapshot preparation.</summary>
    /// <param name="kind">The independent malformed declaration or unavailable companion.</param>
    [Theory]
    [InlineData("negative-offset")]
    [InlineData("negative-size")]
    [InlineData("outside-range")]
    [InlineData("array-limit")]
    [InlineData("stored-limit")]
    [InlineData("missing-companion")]
    public void RejectedRawRangeKeepsOriginalException(string kind)
    {
        byte[] data = [10, 20];
        var entry = Entry(0, 2);
        var type = ArchiveAssetType.Pak;
        switch (kind)
        {
            case "negative-offset": entry.Offset = -1; break;
            case "negative-size": entry.Size = -1; break;
            case "outside-range": entry.Offset = data.Length; break;
            case "array-limit": entry.Size = (long)int.MaxValue + 1; break;
            case "stored-limit":
                type = ArchiveAssetType.Zip;
                entry.CompressedSize = (long)int.MaxValue + 1;
                break;
            case "missing-companion": entry.InCompanion = true; break;
        }
        using var archive = CreateArchive(data, type, [entry]);
        var expected = Record.Exception(() => archive.ReadEntry(entry));
        var actual = Record.Exception(() =>
        {
            using var unexpected = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        });

        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.IsType(expected.GetType(), actual);
        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
    }

    /// <summary>Cancellation wins before malformed range lookup, and a later admitted raw cursor remains usable.</summary>
    [Fact]
    public async Task PreCanceledOpeningPreservesOriginalTokenAndSource()
    {
        byte[] data = [10, 20];
        var good = Entry(0, 2);
        var bad = Entry(long.MaxValue, 2);
        using var archive = CreateArchive(data, ArchiveAssetType.Pre, [good, bad]);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(bad, canceled.Token);
        });

        Assert.Equal(canceled.Token, failure.CancellationToken);
        using var cursor = archive.OpenRead(good, TestContext.Current.CancellationToken);
        Assert.Equal(10, cursor.ReadByte());
        Assert.Equal(new byte[] { 10, 20 }, archive.ReadEntry(good));
    }

    /// <summary>Empty entries and logical seeking retain the prior read-only MemoryStream limits and EOF behavior.</summary>
    [Fact]
    public void EmptyEntriesAndBeyondEofSeekingKeepExistingLogicalBehavior()
    {
        byte[] data = [10, 20];
        var entry = Entry(0, 2);
        var empty = Entry(data.Length, 0);
        using var archive = CreateArchive(data, ArchiveAssetType.Pre, [entry, empty]);
        using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        using var expected = new MemoryStream(data, writable: false);
        Assert.Equal(expected.Seek(7, SeekOrigin.End), cursor.Seek(7, SeekOrigin.End));
        Assert.Equal(expected.ReadByte(), cursor.ReadByte());
        Assert.Equal(expected.Position, cursor.Position);
        cursor.Position = expected.Position = 1;
        Assert.Equal(expected.ReadByte(), cursor.ReadByte());
        Assert.IsType(Record.Exception(() => expected.Seek(-3, SeekOrigin.Begin))!.GetType(),
            Record.Exception(() => cursor.Seek(-3, SeekOrigin.Begin)));
        using var emptyCursor = archive.OpenRead(empty, TestContext.Current.CancellationToken);
        Assert.Equal(0, emptyCursor.Length);
        Assert.Equal(-1, emptyCursor.ReadByte());
        Assert.Throws<NotSupportedException>(() => cursor.WriteByte(1));
    }

    /// <summary>Reports bounded raw-entry allocations and opening time while checking both paths against one resident carrier.</summary>
    /// <remarks>No timing or allocation threshold is asserted; only captured bytes and stream extents are acceptance checks.</remarks>
    [Fact]
    public void EightMiBOpeningReportsOriginalAndSnapshotAllocations()
    {
        byte[] warmBytes = [10, 20, 30, 40];
        var warmEntry = Entry(0, warmBytes.Length);
        using (var warmArchive = CreateArchive(warmBytes, ArchiveAssetType.Pak, [warmEntry]))
        using (var warmOriginal = new MemoryStream(warmArchive.ReadEntry(warmEntry), writable: false))
        using (var warmSnapshot = warmArchive.OpenRead(warmEntry, TestContext.Current.CancellationToken))
        {
            Assert.Equal(warmOriginal.ReadByte(), warmSnapshot.ReadByte());
        }

        const int extent = 8 * 1024 * 1024;
        var carrier = new byte[extent];
        carrier.AsSpan().Fill(0x5A);
        var entry = Entry(0, extent);
        using var archive = CreateArchive(carrier, ArchiveAssetType.Pak, [entry]);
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
        AssertCapturedBytes(original, carrier, buffer);
        AssertCapturedBytes(snapshot, carrier, buffer);
        output.WriteLine($"Raw 8 MiB entry: original={originalAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(originalTimeStart, originalTimeEnd).TotalMilliseconds:F3} ms opening; " +
            $"snapshot={snapshotAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(snapshotTimeStart, snapshotTimeEnd).TotalMilliseconds:F3} ms opening. " +
            "Measurements exclude carrier allocation, fixed-buffer verification, disposal and output formatting.");
    }

    /// <summary>Checks a complete captured cursor through one reusable fixed-size verification buffer.</summary>
    /// <param name="cursor">The independently positioned original or snapshot cursor.</param>
    /// <param name="expected">The existing resident carrier, never copied for expected output.</param>
    /// <param name="buffer">The fixed 64 KiB verification buffer reused by both paths.</param>
    private static void AssertCapturedBytes(Stream cursor, ReadOnlySpan<byte> expected, byte[] buffer)
    {
        Assert.Equal((long)expected.Length, cursor.Length);
        Assert.Equal(0, cursor.Position);
        var checkedBytes = 0;
        int read;
        while ((read = cursor.Read(buffer.AsSpan())) != 0)
        {
            Assert.True(checkedBytes <= expected.Length - read);
            Assert.True(expected.Slice(checkedBytes, read).SequenceEqual(buffer.AsSpan(0, read)));
            checkedBytes += read;
        }
        Assert.Equal(expected.Length, checkedBytes);
        Assert.Equal((long)expected.Length, cursor.Position);
    }

    /// <summary>Creates a synthetic real buffered backend without file payloads or parser/writer fixture coupling.</summary>
    /// <param name="data">The existing caller-owned container bytes.</param>
    /// <param name="type">The archive's original stored-size and flag interpretation.</param>
    /// <param name="entries">Original table occurrence objects.</param>
    /// <param name="companion">Optional exact PAB bytes, retained under the existing companion rule.</param>
    /// <returns>The caller-owned buffered archive with unchanged reload closures.</returns>
    private static BufferArchiveFileSystem CreateArchive(byte[] data, ArchiveAssetType type,
        IReadOnlyList<ArchiveEntry> entries, byte[]? companion = null)
        => new(data, "root.wad::nested.pak", "root.wad", type, 1, entries, null,
            () => data, companion, companion is null ? null : () => companion);

    /// <summary>Creates an original repeated-name occurrence without any lookup or codec inference.</summary>
    /// <param name="offset">The existing stored offset.</param>
    /// <param name="length">The raw byte count, also used for stored ZIP/DTRZ extent.</param>
    /// <param name="flag">The original type-specific overloaded flag.</param>
    /// <returns>The mutable declaration used by the real backend.</returns>
    private static ArchiveEntry Entry(long offset, long length, bool flag = false)
        => new() { Directory = "assets", Name = "shared.bin", Offset = offset, Size = length,
            CompressedSize = length, IsCompressed = flag };
}
