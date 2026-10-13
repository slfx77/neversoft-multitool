using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks captured WAD/HED identity and admission retirement through the actual archive filesystem.</summary>
public sealed class WadCapturedFileSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13, 14];
    private static readonly byte[] SecondBytes = [21, 22, 23];

    /// <summary>Every legacy HED grammar lists and reads the original primary after its naming entry is replaced.</summary>
    /// <param name="dialect">Zero for PS1 names, one for THUG names, or two for hash descriptors.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void LegacyFactoryReplacementPreservesOriginalRangesAndBothReadApis(int dialect)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.wad");
        var fixture = WadRetainedArchiveFixture.Legacy(dialect, FirstBytes, SecondBytes);
        File.WriteAllBytes(path, fixture.Wad);
        File.WriteAllBytes(Path.Combine(directory.Path, "source.HED"), fixture.Hed);
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                captured = OpenPrimary(suppliedPath);
                File.Move(path, Path.Combine(directory.Path, "original.wad"));
                File.WriteAllBytes(path, [99]);
                return captured;
            });

            Assert.NotNull(archive);
            Assert.NotNull(captured);
            Assert.Equal(ArchiveAssetType.Wad, archive.Type);
            Assert.Equal(path, archive.ContainerPath);
            Assert.Equal(1, opens);
            Assert.Equal(new long[] { 0, 4 }, archive.Entries.Select(static entry => entry.Offset));
            Assert.Equal(new long[] { 4, 3 }, archive.Entries.Select(static entry => entry.Size));
            Assert.All(archive.Entries, static entry =>
            {
                Assert.False(entry.IsCompressed);
                Assert.False(entry.InCompanion);
                Assert.Empty(entry.WadIndexNames);
            });
            if (dialect == 0)
            {
                Assert.Equal(["a", "normal.bin"], archive.Entries.Select(static entry => entry.FullName));
            }
            else if (dialect == 1)
            {
                Assert.Equal(["assets/first.bin", "assets/second.bin"],
                    archive.Entries.Select(static entry => entry.FullName));
            }
            else
            {
                Assert.Equal(new uint[] { 0x01020304, 0x01020305 },
                    archive.Entries.Select(static entry => entry.Crc));
            }
            AssertBothReadApis(archive, archive.Entries[0], FirstBytes);
            AssertBothReadApis(archive, archive.Entries[1], SecondBytes);
            Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(path));
            Assert.False(captured.IsClosed);
            archive.Dispose();
            Assert.True(captured.IsClosed);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>The complete localized union keeps selector order, exact provenance and original primary range validation.</summary>
    [Fact]
    public void LocalizedFactoryCapturesOneOrderedSelectionAndRetiresIndexesBeforePublication()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "streamsn.wad");
        byte[] common = [1, 2, 3];
        byte[] french = [31, 32];
        byte[] english = [41, 42, 43, 44];
        File.WriteAllBytes(path, WadRetainedArchiveFixture.SectorCarrier((0, common), (1, french), (2, english)));
        string[] names = ["Streamsne.Hed", "streamsnf.hed", "STREAMSNG.HED", "streamsni.hed", "StReAmSnS.HeD"];
        byte[][] tables =
        [
            WadRetainedArchiveFixture.ThugIndex((@"\streams\vo\en\hello", 2, 4), (@"\streams\fx\common", 0, 3)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/fr/hello", 1, 2)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/en/hello", 2, 4)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/en/hello", 2, 4)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/fr/hello", 1, 2))
        ];
        for (var index = names.Length - 1; index >= 0; index--)
        {
            File.WriteAllBytes(Path.Combine(directory.Path, names[index]), tables[index]);
        }
        var openedPaths = new List<string>();
        var indexes = new List<WadCompanionTestStream>();
        using var captured = OpenPrimary(path);
        using var archive = ArchiveFileSystem.TryOpen(path, _ =>
        {
            File.Move(path, Path.Combine(directory.Path, "original.wad"));
            File.WriteAllBytes(path, [99]);
            return captured;
        }, indexPath =>
        {
            openedPaths.Add(indexPath);
            var input = new WadCompanionTestStream(File.ReadAllBytes(indexPath));
            indexes.Add(input);
            if (indexes.Count == 1)
            {
                // A new same-stem table must not replace the already captured selector set.
                File.WriteAllBytes(Path.Combine(directory.Path, "streamsn.hed"),
                    WadRetainedArchiveFixture.ThugIndex(("replacement.bin", 0, 1)));
            }
            return input;
        });

        Assert.NotNull(archive);
        Assert.Equal(names, openedPaths.Select(static suppliedPath => Path.GetFileName(suppliedPath)));
        Assert.Equal(5, indexes.Count);
        Assert.All(indexes, static index =>
        {
            Assert.True(index.Closed);
            Assert.Equal(1, index.ReleaseAttempts);
        });
        Assert.Equal(["streams/fx/common", "streams/vo/fr/hello", "streams/vo/en/hello"],
            archive.Entries.Select(static entry => entry.FullName));
        Assert.Equal(new long[] { 0, 2048, 4096 }, archive.Entries.Select(static entry => entry.Offset));
        Assert.Equal(new long[] { 3, 2, 4 }, archive.Entries.Select(static entry => entry.Size));
        Assert.Equal(names, archive.Entries[0].WadIndexNames);
        Assert.Equal([names[1], names[4]], archive.Entries[1].WadIndexNames);
        Assert.Equal([names[0], names[2], names[3]], archive.Entries[2].WadIndexNames);
        AssertBothReadApis(archive, archive.Entries[0], common);
        AssertBothReadApis(archive, archive.Entries[1], french);
        AssertBothReadApis(archive, archive.Entries[2], english);
        Assert.False(captured.IsClosed);
        archive.Dispose();
        Assert.True(captured.IsClosed);
    }

    /// <summary>The actual factory reads the captured HED even when its old name immediately points to a different table.</summary>
    [Fact]
    public void CapturedIndexReplacementPreservesOriginalMetadataAndClosesTheOriginalIndex()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.wad");
        var indexPath = Path.Combine(directory.Path, "source.HED");
        var fixture = WadRetainedArchiveFixture.Legacy(1, FirstBytes, SecondBytes);
        File.WriteAllBytes(path, fixture.Wad);
        File.WriteAllBytes(indexPath, fixture.Hed);
        var opens = 0;
        FileStream? capturedIndex = null;
        SafeFileHandle? capturedIndexHandle = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, null, suppliedPath =>
            {
                Assert.Equal(indexPath, suppliedPath);
                opens++;
                capturedIndex = new FileStream(suppliedPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete);
                capturedIndexHandle = capturedIndex.SafeFileHandle;
                File.Move(indexPath, Path.Combine(directory.Path, "original.HED"));
                File.WriteAllBytes(indexPath, WadRetainedArchiveFixture.ThugIndex(("replacement.bin", 0, 1)));
                return capturedIndex;
            });

            Assert.NotNull(archive);
            Assert.NotNull(capturedIndex);
            Assert.NotNull(capturedIndexHandle);
            Assert.Equal(1, opens);
            Assert.False(capturedIndex.CanRead);
            Assert.True(capturedIndexHandle.IsClosed);
            Assert.Equal(["assets/first.bin", "assets/second.bin"],
                archive.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { 0, 4 }, archive.Entries.Select(static entry => entry.Offset));
            AssertBothReadApis(archive, archive.Entries[0], FirstBytes);
            AssertBothReadApis(archive, archive.Entries[1], SecondBytes);
            using var exclusive = new FileStream(Path.Combine(directory.Path, "original.HED"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            capturedIndex?.Dispose();
        }
    }

    /// <summary>A later companion-open failure closes earlier captured HEDs before releasing the primary.</summary>
    [Fact]
    public void PartialIndexOpenFailureReleasesCapturedInputsAndPreservesTheOriginalException()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "streamsn.wad");
        File.WriteAllBytes(path, FirstBytes);
        var table = WadRetainedArchiveFixture.ThugIndex((@"\streams\fx\common", 0, 4));
        string[] names = ["streamsne.hed", "streamsnf.hed", "streamsng.hed"];
        foreach (var name in names)
        {
            File.WriteAllBytes(Path.Combine(directory.Path, name), table);
        }
        using var captured = OpenPrimary(path);
        using var index = new WadCompanionTestStream(table);
        var failure = new IOException("Opening the second original HED failed.");
        var opened = new List<string>();

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenWadWithListing(path,
            _ => captured, suppliedPath =>
            {
                opened.Add(Path.GetFileName(suppliedPath));
                return opened.Count == 1 ? index : throw failure;
            }));

        Assert.Same(failure, actual);
        Assert.Equal(names[..2], opened);
        Assert.True(index.Closed);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.True(captured.IsClosed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>A failed HED close blocks publication and retains the same primary until that prerequisite retries successfully.</summary>
    [Fact]
    public async Task FailedIndexRetirementStaysAheadOfPrimaryRetirementThroughFactoryAndRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "source.wad");
        var fixture = WadRetainedArchiveFixture.Legacy(1, FirstBytes, SecondBytes);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, fixture.Wad, token);
        await File.WriteAllBytesAsync(Path.Combine(directory.Path, "source.HED"), fixture.Hed, token);
        using var captured = OpenPrimary(path);
        using var index = new WadCompanionTestStream(fixture.Hed, failures: 2);
        var opens = 0;

        var actual = Assert.Throws<IOException>(() => ArchiveFileSystem.TryOpen(path, _ => captured, _ =>
        {
            opens++;
            return index;
        }));

        Assert.Same(index.Failure, actual);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(1, opens);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.False(index.Closed);
        Assert.False(captured.IsClosed);
        var retryFailure = await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask());
        Assert.Same(index.Failure, retryFailure);
        Assert.Equal(2, index.ReleaseAttempts);
        Assert.False(index.Closed);
        Assert.False(captured.IsClosed);

        await retirement.DisposeAsync();

        Assert.Equal(3, index.ReleaseAttempts);
        Assert.True(index.Closed);
        Assert.True(captured.IsClosed);
        Assert.Equal(1, opens);
        await using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Checks exact original bytes through array and independent cursor access.</summary>
    /// <param name="archive">The filesystem retaining its captured primary.</param>
    /// <param name="entry">One exact original table occurrence.</param>
    /// <param name="expected">The independently chosen original payload.</param>
    private static void AssertBothReadApis(IArchiveFileSystem archive, ArchiveEntry entry, byte[] expected)
    {
        Assert.Equal(expected, archive.ReadEntry(entry));
        using var input = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var bytes = new byte[expected.Length];
        input.ReadExactly(bytes);
        Assert.Equal(expected, bytes);
        Assert.Equal(-1, input.ReadByte());
    }

    /// <summary>Allows replacing only a synthetic naming entry while keeping the captured original unchanged.</summary>
    /// <param name="path">The test's small original WAD.</param>
    /// <returns>The real owned handle consumed by the filesystem factory.</returns>
    private static SafeFileHandle OpenPrimary(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
