using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks that raw PAK metadata and both read APIs retain the same captured primary and companion.</summary>
public sealed class PakCapturedFileSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13];
    private static readonly byte[] SecondBytes = [21, 22, 23, 24];
    private static readonly uint[] AssetKeys = [0xBADC0001, 0xBADC0002];
    private static readonly string[] RetriedCompanionOrder = ["pending-PAB", "pending-PAB"];

    /// <summary>Resident LE, split LE, mixed GC and raw Xen retain original extents after both names are replaced.</summary>
    /// <param name="layout">The independent raw resident, concatenated companion, GC or Xen layout.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task FactoryReplacementPreservesOriginalListingAndBothReadApis(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(layout, FirstBytes, SecondBytes);
        var replacement = PakRetainedArchiveFixture.Pair(layout, [91, 92, 93, 94, 95], [81, 82]);
        var path = Path.Combine(directory.Path, fixture.Name);
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        if (fixture.Companion is not null)
        {
            await File.WriteAllBytesAsync(companionPath, fixture.Companion, token);
        }
        var primaryOpens = 0;
        var companionOpens = 0;
        SafeFileHandle? primary = null;
        SafeFileHandle? companion = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                primaryOpens++;
                var opened = OpenTestHandle(suppliedPath);
                primary = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + fixture.Name));
                File.WriteAllBytes(suppliedPath, replacement.Primary);
                return opened;
            }, null, suppliedPath =>
            {
                Assert.Equal(companionPath, suppliedPath);
                companionOpens++;
                var opened = OpenTestHandle(suppliedPath);
                companion = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + Path.GetFileName(companionPath)));
                File.WriteAllBytes(suppliedPath, replacement.Companion!);
                return opened;
            });

            Assert.NotNull(archive);
            Assert.IsType<FileArchiveFileSystem>(archive);
            Assert.NotNull(primary);
            Assert.Equal(ArchiveAssetType.Pak, archive.Type);
            Assert.Equal(1, primaryOpens);
            Assert.Equal(fixture.Companion is null ? 0 : 1, companionOpens);
            Assert.Equal(["assets/first.bin", "assets/second.bin"],
                archive.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { fixture.FirstOffset, fixture.SecondOffset },
                archive.Entries.Select(static entry => entry.Offset));
            Assert.Equal(new long[] { FirstBytes.Length, SecondBytes.Length },
                archive.Entries.Select(static entry => entry.Size));
            Assert.Equal(AssetKeys, archive.Entries.Select(static entry => entry.PakAssetChecksum));
            Assert.All(archive.Entries, static entry => Assert.Equal(PakRetainedArchiveFixture.QbType, entry.PakTypeHash));
            Assert.False(archive.Entries[0].InCompanion);
            Assert.Equal(layout == 2, archive.Entries[1].InCompanion);
            Assert.All(archive.Entries, entry => Assert.Equal(fixture.Companion is not null, entry.IsCompressed));
            await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
            await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
            Assert.Equal(replacement.Primary, await File.ReadAllBytesAsync(path, token));
            Assert.False(primary.IsClosed);
            if (companion is not null)
            {
                Assert.Equal(replacement.Companion, await File.ReadAllBytesAsync(companionPath, token));
                Assert.False(companion.IsClosed);
            }

            archive.Dispose();

            Assert.True(primary.IsClosed);
            Assert.True(companion?.IsClosed ?? true);
        }
        finally
        {
            companion?.Dispose();
            primary?.Dispose();
        }
    }

    /// <summary>Historical tiny GC companions remain absent even when exclusive locking would reject opening them.</summary>
    /// <param name="stubSize">The lower and upper ends of the original at-most-32-byte stub rule.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task LockedHistoricalStubIsSkippedWithoutInvokingCompanionOpener(int stubSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "resident.apk.ngc");
        var original = PakRetainedArchiveFixture.Stored(true, true,
            ("assets/first.bin", PakRetainedArchiveFixture.QbType, 0u, FirstBytes),
            ("assets/second.bin", PakRetainedArchiveFixture.QbType, 0u, SecondBytes));
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, original, token);
        await File.WriteAllBytesAsync(companionPath, new byte[stubSize], token);
        await using var locked = new FileStream(companionPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var companionOpens = 0;
        using var archive = ArchiveFileSystem.TryOpen(path, OpenTestHandle, null, _ =>
        {
            companionOpens++;
            throw new IOException("A historical stub must not be opened.");
        });

        Assert.NotNull(archive);
        Assert.IsType<FileArchiveFileSystem>(archive);
        Assert.Equal(0, companionOpens);
        Assert.All(archive.Entries, static entry => Assert.False(entry.IsCompressed));
        Assert.All(archive.Entries, static entry => Assert.False(entry.InCompanion));
        await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
        await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
    }

    /// <summary>An admitted raw zero-byte placeholder preserves the existing empty filesystem result and handle lifetime.</summary>
    [Fact]
    public async Task RawEmptyListingReturnsFilesystemOwningItsCapturedHandle()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "empty.pak.ps2");
        var original = PakRetainedArchiveFixture.Stored(false, true,
            ("assets/empty.bin", PakRetainedArchiveFixture.QbType, 0u, []));
        await File.WriteAllBytesAsync(path, original, token);
        using var captured = OpenTestHandle(path);
        using var archive = ArchiveFileSystem.TryOpen(path, _ => captured, null, null);

        Assert.NotNull(archive);
        Assert.IsType<FileArchiveFileSystem>(archive);
        Assert.Empty(archive.Entries);
        Assert.False(captured.IsClosed);

        archive.Dispose();

        Assert.True(captured.IsClosed);
    }

    /// <summary>A selected PAB opener failure propagates unchanged after the already captured primary closes.</summary>
    [Fact]
    public async Task CompanionOpenFailureReleasesCapturedPrimary()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(1, FirstBytes, SecondBytes);
        var path = Path.Combine(directory.Path, fixture.Name);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(PakArchive.GetPabPath(path), fixture.Companion!, token);
        using var captured = OpenTestHandle(path);
        var failure = new IOException("Opening the selected original PAB failed.");
        var companionOpens = 0;

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenPakWithListing(path,
            _ => captured, _ =>
            {
                companionOpens++;
                throw failure;
            }));

        Assert.Same(failure, actual);
        Assert.Equal(1, companionOpens);
        Assert.True(captured.IsClosed);
        await using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>A marked PAB opener failure retains its prerequisite ahead of the captured primary through retry.</summary>
    [Fact]
    public async Task MarkedCompanionOpenFailureRetainsPrimaryUntilPrerequisiteRetires()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(1, FirstBytes, SecondBytes);
        var path = Path.Combine(directory.Path, fixture.Name);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(PakArchive.GetPabPath(path), fixture.Companion!, token);
        using var captured = OpenTestHandle(path);
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("pending-PAB", order, failures: 1);
        var failure = new IOException("The selected PAB opener left a prerequisite pending.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;

        var actual = Assert.Throws<IOException>(() => ArchiveFileSystem.TryOpen(path, _ => captured,
            null, _ => throw failure));

        Assert.Same(failure, actual);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.False(captured.IsClosed);
        Assert.Equal(0, prerequisite.Attempts);
        Assert.Same(prerequisite.Failure,
            await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask()));
        Assert.False(captured.IsClosed);
        Assert.Equal(1, prerequisite.Attempts);

        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        Assert.True(captured.IsClosed);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.Equal(RetriedCompanionOrder, order);
    }

    /// <summary>Reads exact original payloads through independently positioned array and cursor APIs.</summary>
    /// <param name="archive">The filesystem retaining its captured physical source.</param>
    /// <param name="entry">The exact original occurrence without another name lookup.</param>
    /// <param name="expected">The independently chosen original bytes.</param>
    /// <param name="token">The test's cancellation token for cursor reads.</param>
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

    /// <summary>Permits naming-entry replacement while leaving the synthetic captured file's bytes unchanged.</summary>
    /// <param name="path">The small synthetic primary or companion.</param>
    /// <returns>The original physical handle consumed by the actual factory.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
