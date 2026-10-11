using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks verified JAR snapshots against the existing central-directory array reader and source lifetime.</summary>
/// <param name="output">Receives bounded allocation and opening-time observations without performance thresholds.</param>
public sealed class JarEntrySnapshotTests(ITestOutputHelper output)
{
    /// <summary>The first same-basename member's independent expected bytes.</summary>
    private static readonly byte[] _firstPayload = [31, 32, 33];

    /// <summary>The second same-basename member's independent expected bytes.</summary>
    private static readonly byte[] _secondPayload = [41, 42, 43];

    /// <summary>The small known payload used for admission, corruption and cancellation checks.</summary>
    private static readonly byte[] _validationPayload = [10, 20, 30, 40, 50];

    /// <summary>The factory's real compressed data-descriptor route captures exact bytes and preserves fresh mutable array results.</summary>
    [Fact]
    public async Task CompressedDescriptorMemberCapturesExactBytesBeforeArchiveRetirement()
    {
        var payload = new byte[200_003];
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] = (byte)(index % 251);
        }

        var package = JarArchiveTests.Package(("assets/game.bin", payload));
        var central = FindCentralRecord(package, "assets/game.bin");
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(central + 10)));
        Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(central + 20)) < payload.Length);
        var local = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(central + 42)));
        Assert.NotEqual(0, BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(local + 6)) & 8);
        using var archive = OpenArchive(package);
        var entry = archive.FindByPath("assets/game.bin");
        Assert.NotNull(entry);
        var array = archive.ReadEntry(entry);
        Assert.Equal(payload, array);
        array[0] ^= 0xff;
        var independent = archive.ReadEntry(entry);
        Assert.NotSame(array, independent);
        Assert.Equal(payload, independent);
        await using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.IsType<SnapshotArchiveEntryStream>(cursor);
        Assert.Equal(payload.Length, cursor.Length);
        archive.Dispose();
        package.AsSpan().Clear();
        var actual = new byte[payload.Length];

        await cursor.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);

        Assert.Equal(payload, actual);
        Assert.Equal(-1, cursor.ReadByte());
        Assert.Throws<ObjectDisposedException>(() => archive.ReadEntry(entry));
        Assert.Throws<ObjectDisposedException>(() => archive.OpenRead(entry, TestContext.Current.CancellationToken));
    }

    /// <summary>Independent positions, logical seeks, empty entries and read tokens survive opening-token cancellation and sibling disposal.</summary>
    [Fact]
    public async Task CapturedCursorsKeepIndependentCancellationSeekAndDisposal()
    {
        using var archive = OpenArchive(JarArchiveTests.Package(("game.bin", _validationPayload), ("empty.bin", [])));
        var entry = archive.FindByPath("game.bin");
        var empty = archive.FindByPath("empty.bin");
        Assert.NotNull(entry);
        Assert.NotNull(empty);
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var first = archive.OpenRead(entry, opening.Token);
        await using var second = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        await using var emptyCursor = archive.OpenRead(empty, TestContext.Current.CancellationToken);
        await opening.CancelAsync();
        using var canceledRead = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceledRead.CancelAsync();
        var buffer = new byte[1];
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            first.ReadAsync(buffer.AsMemory(), canceledRead.Token).AsTask());
        Assert.Equal(canceledRead.Token, failure.CancellationToken);
        failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            first.ReadAsync(buffer, 0, buffer.Length, canceledRead.Token));
        Assert.Equal(canceledRead.Token, failure.CancellationToken);
        Assert.Equal(0, first.Position);
        Assert.Equal(0, second.Position);
        Assert.Equal(1, await first.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken));
        Assert.Equal(10, buffer[0]);
        using var expected = new MemoryStream(_validationPayload, writable: false);
        Assert.Equal(expected.Seek(7, SeekOrigin.End), first.Seek(7, SeekOrigin.End));
        Assert.Equal(expected.ReadByte(), first.ReadByte());
        Assert.Equal(expected.Position, first.Position);
        first.Position = 1;
        Assert.Equal(20, first.ReadByte());
        Assert.Throws<IOException>(() => first.Seek(-1, SeekOrigin.Begin));
        Assert.Throws<ArgumentOutOfRangeException>(() => first.Position = (long)int.MaxValue + 1);
        Assert.True(first.CanRead);
        Assert.True(first.CanSeek);
        Assert.False(first.CanWrite);
        Assert.Throws<NotSupportedException>(() => first.WriteByte(1));
        Assert.Equal(0, emptyCursor.Length);
        Assert.Equal(-1, emptyCursor.ReadByte());
        Assert.Empty(archive.ReadEntry(empty));
        await first.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());
        Assert.False(first.CanRead);
        Assert.Equal(10, second.ReadByte());
        second.Position = second.Length;
        Assert.Equal(0, await second.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken));
        Assert.Equal(_validationPayload.Length, second.Position);
        Assert.Equal(_validationPayload, archive.ReadEntry(entry));
    }

    /// <summary>Original member admission errors remain identical for array reads and stream preparation.</summary>
    /// <param name="kind">The foreign object or independently malformed central-directory declaration.</param>
    [Theory]
    [InlineData("foreign")]
    [InlineData("negative-ordinal")]
    [InlineData("large-ordinal")]
    [InlineData("path")]
    [InlineData("size")]
    [InlineData("crc")]
    public void InvalidMemberPreservesOriginalAdmissionError(string kind)
    {
        using var archive = OpenArchive(JarArchiveTests.Package(("game.bin", _validationPayload)));
        var entry = archive.FindByPath("game.bin");
        Assert.NotNull(entry);
        switch (kind)
        {
            case "foreign":
                entry = new ArchiveEntry { Name = entry.Name, Directory = entry.Directory, Offset = entry.Offset,
                    Size = entry.Size, CompressedSize = entry.CompressedSize, Crc = entry.Crc };
                break;
            case "negative-ordinal": entry.Offset = -1; break;
            case "large-ordinal": entry.Offset = long.MaxValue; break;
            case "path": entry.Name = "different.bin"; break;
            case "size": entry.Size++; break;
            case "crc": entry.Crc ^= 1; break;
        }

        var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        });

        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(kind switch
        {
            "foreign" => "JAR entry belongs to a different archive.",
            "negative-ordinal" or "large-ordinal" => "JAR member ordinal is outside the central directory.",
            _ => "JAR member does not match its central-directory entry."
        }, actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
    }

    /// <summary>Actual decompressed length and CRC failures retain the original diagnostics rather than admitting a partial snapshot.</summary>
    /// <param name="truncated">Whether the directory overstates decoded length instead of recording the wrong CRC.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CorruptMemberPreservesOriginalDecodeError(bool truncated)
    {
        var package = JarArchiveTests.Package(("game.bin", _validationPayload));
        var central = FindCentralRecord(package, "game.bin");
        if (truncated)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(central + 24), (uint)_validationPayload.Length + 1);
        }
        else
        {
            package[central + 16] ^= 1;
        }

        using var archive = OpenArchive(package);
        var entry = archive.FindByPath("game.bin");
        Assert.NotNull(entry);
        var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        });

        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(truncated ? "Truncated JAR member: game.bin" : "JAR member failed length/CRC validation: game.bin", actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
    }

    /// <summary>A canceled opening rejects even a foreign member before admission and retains the original token and usable archive.</summary>
    [Fact]
    public async Task PreCanceledOpeningPreservesOriginalTokenAndAdmissionPriority()
    {
        using var archive = OpenArchive(JarArchiveTests.Package(("game.bin", _validationPayload)));
        var entry = archive.FindByPath("game.bin");
        Assert.NotNull(entry);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(new ArchiveEntry { Offset = long.MaxValue }, canceled.Token);
        });

        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(_validationPayload, archive.ReadEntry(entry));
        await using var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.Equal(10, cursor.ReadByte());
        archive.Dispose();
        failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, canceled.Token);
        });
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(20, cursor.ReadByte());
    }

    /// <summary>Duplicate basenames keep directory and occurrence identity through both actual adapters and the existing source lease.</summary>
    [Fact]
    public async Task SourceAdaptersRetainQualifiedMembersAndOneSourceOwner()
    {
        var archive = OpenArchive(JarArchiveTests.Package(("first/game.bin", _firstPayload), ("second/game.bin", _secondPayload)));
        var owner = new ExploreArchiveSource(archive.ContainerPath, archive);
        await using var session = new BrowserSession();
        var token = TestContext.Current.CancellationToken;
        await session.ReplaceAsync(owner, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = owner.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var firstEntry = archive.FindByPath("first/game.bin");
        var secondEntry = archive.FindByPath("second/game.bin");
        Assert.NotNull(firstEntry);
        Assert.NotNull(secondEntry);
        Assert.Same(firstEntry, archive.FindByName("game.bin"));
        Assert.Equal(2, archive.FindAllByName("game.bin").Count);
        var selected = new ArchiveAssetSource(backend, secondEntry);
        var reference = owner.GetReference(selected);
        Assert.Equal("second/game.bin", reference.Path);
        Assert.NotNull(reference.OccurrenceId);
        await using (var entryCursor = selected.OpenRead(token))
        await using (var exploreCursor = await owner.OpenReadAsync(reference, token))
        await using (var firstCursor = await owner.OpenReadAsync(new AssetReference(owner.Id, firstEntry.FullName), token))
        {
            Assert.IsType<SnapshotArchiveEntryStream>(entryCursor);
            Assert.IsType<SnapshotArchiveEntryStream>(exploreCursor);
            await session.ReplaceAsync(new FolderAssetSource(AppContext.BaseDirectory), token);
            Assert.True(lease.Snapshot.CancellationToken.IsCancellationRequested);
            var actual = new byte[3];
            await entryCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(_secondPayload, actual);
            await exploreCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(_secondPayload, actual);
            await firstCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(_firstPayload, actual);
            Assert.True(owner.Owns(selected));
        }

        Assert.True(owner.Owns(selected));
        Assert.Equal(_secondPayload, selected.ReadBytes());
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => owner.BorrowLegacyBackend());
    }

    /// <summary>Reports warmed array-backed and snapshot opening costs for one compressed eight-MiB member.</summary>
    /// <remarks>Only bytes and extents are asserted; timing and allocations are observations without performance thresholds.</remarks>
    [Fact]
    public void EightMiBOpeningReportsOriginalAndSnapshotAllocations()
    {
        using (var warmArchive = OpenArchive(JarArchiveTests.Package(("game.bin", _validationPayload))))
        {
            var warmEntry = warmArchive.FindByPath("game.bin");
            Assert.NotNull(warmEntry);
            using var warmOriginal = new MemoryStream(warmArchive.ReadEntry(warmEntry), writable: false);
            using var warmSnapshot = warmArchive.OpenRead(warmEntry, TestContext.Current.CancellationToken);
            Assert.Equal(warmOriginal.ReadByte(), warmSnapshot.ReadByte());
        }

        const int extent = 8 * 1024 * 1024;
        var payload = new byte[extent];
        payload.AsSpan().Fill(0x5A);
        using var archive = OpenArchive(JarArchiveTests.Package(("game.bin", payload)));
        var entry = archive.FindByPath("game.bin");
        Assert.NotNull(entry);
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

        output.WriteLine($"JAR 8 MiB member: original={originalAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(originalTimeStart, originalTimeEnd).TotalMilliseconds:F3} ms opening; " +
            $"snapshot={snapshotAllocation} allocated bytes, " +
            $"{Stopwatch.GetElapsedTime(snapshotTimeStart, snapshotTimeEnd).TotalMilliseconds:F3} ms opening. " +
            "Measurements exclude package/payload preparation, fixed-buffer verification, disposal and output formatting.");
    }

    /// <summary>Opens the actual central-directory filesystem through the archive factory without writing package files.</summary>
    /// <param name="package">The retained synthetic package produced by the existing descriptor fixture.</param>
    /// <returns>The filesystem owned by the test or transferred to one Explore source.</returns>
    private static IArchiveFileSystem OpenArchive(byte[] package)
    {
        var archive = ArchiveFileSystem.TryOpen(package, "fixture.jar", Path.Combine(AppContext.BaseDirectory, "fixture.jar"));
        Assert.NotNull(archive);
        Assert.IsType<JarArchiveFileSystem>(archive);
        Assert.Equal(ArchiveAssetType.Jar, archive.Type);
        return archive;
    }

    /// <summary>Locates one small fixture's exact central-directory record for narrowly scoped metadata corruption.</summary>
    /// <param name="package">The bounded package produced by the existing fixture.</param>
    /// <param name="name">The complete UTF-8 member path to locate.</param>
    /// <returns>The start of that member's standard 46-byte central header.</returns>
    /// <exception cref="InvalidDataException">The requested fixture record is absent.</exception>
    private static int FindCentralRecord(byte[] package, string name)
    {
        for (var offset = 0; offset <= package.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(offset)) != 0x02014B50)
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + 28));
            if (length <= package.Length - offset - 46
                && Encoding.UTF8.GetString(package, offset + 46, length) == name)
            {
                return offset;
            }
        }

        throw new InvalidDataException("Synthetic JAR member is absent from the central directory.");
    }
}
