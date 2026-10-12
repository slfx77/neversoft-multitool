using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks that NDS listing and subsequent member reads share one owned physical source identity.</summary>
public sealed class NdsCapturedFileSourceTests
{
    private static readonly byte[] RootBytes = [11, 12, 13];
    private static readonly byte[] ChildBytes = [21, 22];

    /// <summary>The actual NDS factory lists and reads the captured original after its naming entry changes.</summary>
    /// <param name="deletePath">Whether the original name disappears instead of naming a different ROM.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PathReplacementDuringOpeningPreservesOriginalListingAndBothReadApis(bool deletePath)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        var rom = NdsStreamingInputTests.BuildRom();
        File.WriteAllBytes(path, rom);
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                captured = OpenTestHandle(suppliedPath);
                if (deletePath)
                {
                    File.Delete(path);
                }
                else
                {
                    // Moving to an unused name avoids altering the captured file's bytes or replacing a held target.
                    File.Move(path, Path.Combine(directory.Path, "original.nds"));
                    var replacement = NdsStreamingInputTests.BuildRom("replacement.bin");
                    replacement[0x4000] = 99;
                    File.WriteAllBytes(path, replacement);
                }
                return captured;
            });

            Assert.NotNull(archive);
            Assert.NotNull(captured);
            Assert.Equal(ArchiveAssetType.Nds, archive.Type);
            Assert.Equal(1, opens);
            Assert.Equal(3, archive.Entries.Count);
            var root = Assert.Single(archive.Entries, entry => entry.FullName == "root.bin");
            var child = Assert.Single(archive.Entries, entry => entry.FullName == "sub/child.bin");
            Assert.DoesNotContain(archive.Entries, entry => entry.Name == "replacement.bin");
            Assert.Equal(rom.AsSpan(0, 0x200).ToArray(), archive.ReadEntry(Assert.Single(archive.Entries,
                entry => entry.FullName == "_system/header.bin")));
            Assert.Equal(RootBytes, archive.ReadEntry(root));
            using (var cursor = archive.OpenRead(child, TestContext.Current.CancellationToken))
            {
                var bytes = new byte[ChildBytes.Length];
                cursor.ReadExactly(bytes);
                Assert.Equal(ChildBytes, bytes);
                Assert.Equal(-1, cursor.ReadByte());
            }
            Assert.False(captured.IsClosed);
            Assert.Equal(!deletePath, File.Exists(path));
            archive.Dispose();
            Assert.True(captured.IsClosed);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Empty, truncated and CRC-invalid physical files keep the public factory's ordinary null result.</summary>
    [Fact]
    public void UnparseablePhysicalRomsReturnNullWithoutOpeningACapturedSource()
    {
        using var directory = new AudioConversionTestDirectory();
        var valid = NdsStreamingInputTests.BuildRom();
        var invalid = NdsStreamingInputTests.BuildRom();
        invalid[0x15C] = 0;
        byte[][] originals = [[], valid[..0x100], invalid];
        var path = Path.Combine(directory.Path, "invalid.nds");
        var opens = 0;
        foreach (var original in originals)
        {
            File.WriteAllBytes(path, original);

            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                opens++;
                return OpenTestHandle(suppliedPath);
            });

            Assert.Null(archive);
            Assert.Equal(0, opens);
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    /// <summary>An ordinary listing failure propagates unchanged after releasing the captured physical handle.</summary>
    [Fact]
    public void ListingFailureReleasesTheCapturedHandle()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        File.WriteAllBytes(path, NdsStreamingInputTests.BuildRom());
        var failure = new IOException("Original captured NDS listing failed.");
        using var captured = OpenTestHandle(path);

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenWithListing(path,
            ArchiveAssetType.Nds, _ => throw failure, _ => captured));

        Assert.Same(failure, actual);
        Assert.True(captured.IsClosed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>A marked prerequisite must finish retirement before the failed listing's original handle can close.</summary>
    [Fact]
    public async Task MarkedListingFailureRetainsHandleUntilPrerequisiteRetrySucceeds()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, NdsStreamingInputTests.BuildRom(), token);
        var closeFailure = new IOException("Original listing prerequisite retirement failed.");
        var prerequisite = new NdsStreamingTestInput([], 0) { DisposeFailure = closeFailure };
        await using var pending = new MediaInputOwner(prerequisite);
        var failure = new InvalidDataException("Original captured NDS metadata failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
        using var captured = OpenTestHandle(path);

        var actual = Assert.Throws<InvalidDataException>(() => FileArchiveFileSystem.OpenWithListing(path,
            ArchiveAssetType.Nds, _ => throw failure, _ => captured));

        Assert.Same(failure, actual);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.False(captured.IsClosed);
        Assert.Equal(0, prerequisite.DisposeAttempts);
        var actualClose = await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask());
        Assert.Same(closeFailure, actualClose);
        Assert.False(captured.IsClosed);
        Assert.False(prerequisite.Closed);
        Assert.Equal(1, prerequisite.DisposeAttempts);

        await retirement.DisposeAsync();

        Assert.True(prerequisite.Closed);
        Assert.Equal(2, prerequisite.DisposeAttempts);
        Assert.True(captured.IsClosed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>The actual factory propagates a marked opener failure without replacing it with an ordinary null result.</summary>
    [Fact]
    public async Task MarkedOpenerFailurePropagatesThroughTheActualFactory()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        await File.WriteAllBytesAsync(path, NdsStreamingInputTests.BuildRom(), TestContext.Current.CancellationToken);
        var prerequisite = new NdsStreamingTestInput([], 0);
        await using var pending = new MediaInputOwner(prerequisite);
        var failure = new IOException("Original captured NDS opener failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
        var opens = 0;

        var actual = Assert.Throws<IOException>(() => ArchiveFileSystem.TryOpen(path, _ =>
        {
            opens++;
            throw failure;
        }));

        Assert.Same(failure, actual);
        Assert.Same(pending, actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(1, opens);
        Assert.False(prerequisite.Closed);
        Assert.Equal(0, prerequisite.DisposeAttempts);

        await pending.DisposeAsync();

        Assert.True(prerequisite.Closed);
        Assert.Equal(1, prerequisite.DisposeAttempts);
    }

    /// <summary>Listing receives a borrowed cursor whose disposal cannot close the filesystem's captured original.</summary>
    [Fact]
    public void BorrowedListingCursorLeavesHandleOwnedByTheFilesystem()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        File.WriteAllBytes(path, NdsStreamingInputTests.BuildRom());
        using var captured = OpenTestHandle(path);
        using var archive = FileArchiveFileSystem.OpenWithListing(path, ArchiveAssetType.Nds, input =>
        {
            var entries = NdsRomArchive.GetFileList(input);
            input.Dispose();
            Assert.False(captured.IsClosed);
            return entries;
        }, _ => captured);

        Assert.False(captured.IsClosed);
        Assert.Equal(RootBytes, archive.ReadEntry(Assert.Single(archive.Entries, entry => entry.FullName == "root.bin")));
        archive.Dispose();
        Assert.True(captured.IsClosed);
    }

    /// <summary>The actual captured-source factory admits a sparse opaque body without a source-sized managed array.</summary>
    [Fact]
    public void SparseRomOpeningUsesOneCapturedHandleAndBoundedAllocations()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.nds");
        var rom = NdsStreamingInputTests.BuildRom();
        File.WriteAllBytes(path, rom);
        using (var warm = ArchiveFileSystem.TryOpen(path))
        {
            Assert.NotNull(warm);
        }
        using (var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            output.SetLength(8 * 1024 * 1024);
        }
        var opens = 0;
        SafeFileHandle? captured = null;
        Func<string, SafeFileHandle> opener = suppliedPath =>
        {
            opens++;
            captured = OpenTestHandle(suppliedPath);
            return captured;
        };
        var before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, opener);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.NotNull(archive);
            Assert.Equal(1, opens);
            Assert.True(allocated < 4 * 1024 * 1024, $"Captured NDS opening allocated {allocated} managed bytes.");
            Assert.Equal(3, archive.Entries.Count);
            Assert.Equal(RootBytes, archive.ReadEntry(Assert.Single(archive.Entries, entry => entry.FullName == "root.bin")));
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Opens the test's original with delete sharing solely to exercise naming-entry replacement.</summary>
    /// <param name="path">The small synthetic original, never a private corpus file.</param>
    /// <returns>The real owned physical handle consumed by the factory.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
