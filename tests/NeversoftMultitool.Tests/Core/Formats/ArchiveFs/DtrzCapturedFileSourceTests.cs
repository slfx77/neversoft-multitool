using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks retained DTRZ source identity and borrowed listing cursor ownership through the existing grammar.</summary>
public sealed class DtrzCapturedFileSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13];
    private static readonly byte[] SecondBytes = [21, 22, 23, 24];
    private static readonly string[] MemberNames = ["boards/first.bin", "boards/second.bin"];

    /// <summary>The actual factory lists and reads the same original source after replacement and subsequent deletion.</summary>
    [Fact]
    public async Task FactoryReplacementAndDeletionKeepOriginalMetadataAndBothReadApis()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = DtrzStreamExtractionTests.Build(
            ("first.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("second.bin", 4u, static stream => stream.Write(SecondBytes)));
        var replacement = DtrzStreamExtractionTests.Build(
            ("changed-first.bin", 5u, static stream => stream.Write([91, 92, 93, 94, 95])),
            ("changed-second.bin", 2u, static stream => stream.Write([81, 82])));
        var path = Path.Combine(directory.Path, "game_data.dz");
        await File.WriteAllBytesAsync(path, fixture.Data, token);
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var openedArchive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                var opened = OpenTestHandle(suppliedPath);
                captured = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "captured-original.dz"));
                File.WriteAllBytes(suppliedPath, replacement.Data);
                return opened;
            });
            var archive = Assert.IsType<FileArchiveFileSystem>(openedArchive);
            Assert.NotNull(captured);
            Assert.Equal(ArchiveAssetType.Dtrz, archive.Type);
            Assert.Equal(1, opens);
            AssertOriginalMetadata(archive.Entries, fixture.Data, fixture.PayloadOffsets);
            await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
            await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
            Assert.Equal(replacement.Data, await File.ReadAllBytesAsync(path, token));
            File.Delete(path);

            await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
            await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);

            Assert.False(File.Exists(path));
            Assert.Equal(1, opens);
            Assert.False(captured.IsClosed);
            archive.Dispose();
            Assert.True(captured.IsClosed);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Successful borrowed listing reads from zero through short reads and preserves the caller's position and lifetime.</summary>
    [Fact]
    public void BorrowedListingPreservesOriginalCursorAndOwnership()
    {
        var fixture = DtrzStreamExtractionTests.Build(
            ("first.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("second.bin", 4u, static stream => stream.Write(SecondBytes)));
        using var source = new DtrzExtractionTestStream(fixture.Data, maximumReadBytes: 2);
        var originalPosition = source.Length - 1;
        source.Position = originalPosition;

        var entries = DtrzArchive.GetFileList(source);

        AssertOriginalMetadata(entries, fixture.Data, fixture.PayloadOffsets);
        Assert.Equal(originalPosition, source.Position);
        Assert.False(source.Closed);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.InRange(source.MaximumRequestedBytes, 1, 10);
    }

    /// <summary>A rejected duplicate directory preserves the borrowed source's original cursor and lifetime.</summary>
    [Fact]
    public void MalformedBorrowedListingPreservesOriginalCursorAndOwnership()
    {
        var fixture = DtrzStreamExtractionTests.Build(
            ("same.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("same.bin", 4u, static stream => stream.Write(SecondBytes)));
        using var source = new DtrzExtractionTestStream(fixture.Data, maximumReadBytes: 2);
        var originalPosition = source.Length;
        source.Position = originalPosition;

        var failure = Assert.Throws<InvalidDataException>(() => DtrzArchive.GetFileList(source));

        Assert.Contains("repeats a filename", failure.Message, StringComparison.Ordinal);
        Assert.Equal(originalPosition, source.Position);
        Assert.False(source.Closed);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>An injected original member-header I/O failure propagates unchanged and restores the borrowed cursor.</summary>
    [Fact]
    public void BorrowedListingReadFailurePreservesExactErrorCursorAndOwnership()
    {
        var fixture = DtrzStreamExtractionTests.Build(
            ("first.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("second.bin", 4u, static stream => stream.Write(SecondBytes)));
        var failure = new IOException("Reading the original DTRZ member header failed.");
        var failureOffset = fixture.PayloadOffsets[0] - 7;
        using var source = new DtrzExtractionTestStream(fixture.Data, maximumReadBytes: 2)
        {
            ReadFailure = failure,
            FailureOffset = failureOffset
        };
        var originalPosition = source.Length;
        source.Position = originalPosition;

        var actual = Assert.Throws<IOException>(() => DtrzArchive.GetFileList(source));

        Assert.Same(failure, actual);
        Assert.Equal(failureOffset, source.FailureReadPosition);
        Assert.Equal(originalPosition, source.Position);
        Assert.False(source.Closed);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>Malformed metadata captured after ordinary detection is rejected and its single acquired handle closes.</summary>
    [Fact]
    public async Task ActualFactoryRejectsCapturedMalformedDirectoryAndClosesOnlyAcquiredHandle()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = DtrzStreamExtractionTests.Build(
            ("first.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("second.bin", 4u, static stream => stream.Write(SecondBytes)));
        var malformed = DtrzStreamExtractionTests.Build(
            ("same.bin", 3u, static stream => stream.Write(FirstBytes)),
            ("same.bin", 4u, static stream => stream.Write(SecondBytes)));
        var path = Path.Combine(directory.Path, "game_data.dz");
        await File.WriteAllBytesAsync(path, fixture.Data, token);
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                File.WriteAllBytes(suppliedPath, malformed.Data);
                var opened = OpenTestHandle(suppliedPath);
                captured = opened;
                return opened;
            });

            Assert.Null(archive);
            Assert.Equal(1, opens);
            Assert.NotNull(captured);
            Assert.True(captured.IsClosed);
            await using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Checks naming, raw DEFLATE coordinates and both declared extents against the independent existing writer.</summary>
    /// <param name="entries">The exact original source-order occurrences.</param>
    /// <param name="data">The independently authored complete carrier.</param>
    /// <param name="payloadOffsets">The writer's exact raw DEFLATE starts, already excluding fixed member headers.</param>
    private static void AssertOriginalMetadata(IReadOnlyList<ArchiveEntry> entries, byte[] data, long[] payloadOffsets)
    {
        Assert.Equal(MemberNames, entries.Select(static entry => entry.FullName));
        Assert.Equal(payloadOffsets, entries.Select(static entry => entry.Offset));
        Assert.Equal(FirstBytes.Length, entries[0].Size);
        Assert.Equal(SecondBytes.Length, entries[1].Size);
        Assert.Equal(payloadOffsets[1] - 10 - payloadOffsets[0], entries[0].CompressedSize);
        Assert.Equal(data.LongLength - payloadOffsets[1], entries[1].CompressedSize);
        Assert.All(entries, static entry => Assert.True(entry.IsCompressed));
    }

    /// <summary>Checks independently owned decoded arrays and snapshot cursors against the original literal member body.</summary>
    /// <param name="archive">The filesystem retaining the original captured physical source.</param>
    /// <param name="entry">The exact source-order occurrence.</param>
    /// <param name="expected">The independently chosen decoded bytes.</param>
    /// <param name="token">The test cancellation token for cursor reads.</param>
    private static async Task AssertBothReadApisAsync(IArchiveFileSystem archive, ArchiveEntry entry,
        byte[] expected, CancellationToken token)
    {
        Assert.Equal(expected, archive.ReadEntry(entry));
        await using var input = archive.OpenRead(entry, token);
        var bytes = new byte[expected.Length];
        await input.ReadExactlyAsync(bytes, token);
        Assert.Equal(expected, bytes);
        Assert.Equal(0, await input.ReadAsync(new byte[1], token));
    }

    /// <summary>Permits replacement and deletion of only the synthetic name while its original file remains captured.</summary>
    /// <param name="path">The tiny independent original carrier.</param>
    /// <returns>The physical handle consumed by the actual factory.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
