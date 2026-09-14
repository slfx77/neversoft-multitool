using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks real stored-entry streams against independent bytes and the unchanged array reader.</summary>
public sealed class ArchiveFileStreamTests
{
    /// <summary>Original same-name WAD occurrences keep separate cursors and disposing a stream leaves its archive readable.</summary>
    [Fact]
    public async Task DuplicateWadEntriesRetainOriginalRangesAndIndependentCursors()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await fixture.WriteWadAsync(token,
            ("video/intro.vid", new byte[] { 11, 12, 13 }),
            ("video/intro.vid", new byte[] { 21, 22, 23, 24 }));
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Equal(archive.Entries[0].FullName, archive.Entries[1].FullName);
        await using var first = archive.OpenRead(archive.Entries[0], token);
        await using var second = archive.OpenRead(archive.Entries[1], token);
        var one = new byte[1];
        await first.ReadExactlyAsync(one, token);
        Assert.Equal(new byte[] { 11 }, one);
        var secondBytes = new byte[4];
        await second.ReadExactlyAsync(secondBytes, token);
        Assert.Equal(new byte[] { 21, 22, 23, 24 }, secondBytes);
        var remainder = new byte[2];
        await first.ReadExactlyAsync(remainder, token);
        Assert.Equal(new byte[] { 12, 13 }, remainder);
        Assert.Equal(0, await first.ReadAsync(one, token));
        await first.DisposeAsync();
        second.Position = 0;
        await second.ReadExactlyAsync(one, token);
        Assert.Equal(new byte[] { 21 }, one);
        Assert.Equal(new byte[] { 11, 12, 13 }, archive.ReadEntry(archive.Entries[0]));
    }

    /// <summary>PAK flags retain main, raw-companion and rollover offsets without treating the overloaded compression flag as decoding.</summary>
    /// <param name="placement">The independent source range rule under test.</param>
    [Theory]
    [InlineData("main")]
    [InlineData("companion")]
    [InlineData("rollover")]
    public async Task PakStreamsPreserveCompanionAndRolloverRules(string placement)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var mainPath = Path.Combine(directory.Path, "archive.pak.ps2");
        var companionPath = Path.Combine(directory.Path, "archive.pab.ps2");
        byte[] primary = [10, 11, 12, 13, 14, 15];
        var companion = Enumerable.Range(40, 40).Select(value => checked((byte)value)).ToArray();
        await File.WriteAllBytesAsync(mainPath, primary, token);
        await File.WriteAllBytesAsync(companionPath, companion, token);
        var entry = new ArchiveEntry
        {
            Name = "intro.sfd", Directory = "video", Size = 3, CompressedSize = 1,
            IsCompressed = true, InCompanion = placement == "companion",
            Offset = placement switch
            {
                "main" => 2,
                "companion" => 3,
                _ => primary.Length + 3
            }
        };
        using var archive = new FileArchiveFileSystem(mainPath, ArchiveAssetType.Pak, [entry], companionPath);
        byte[] expected = placement == "main" ? [12, 13, 14] : [43, 44, 45];
        Assert.Equal(expected, archive.ReadEntry(entry));
        await using var stream = archive.OpenRead(entry, token);
        Assert.Equal(3, stream.Length);
        var actual = new byte[3];
        await stream.ReadExactlyAsync(actual, token);
        Assert.Equal(expected, actual);
        Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
    }

    /// <summary>A missing or stub companion keeps the same explicit failure before a stream can expose primary data.</summary>
    /// <param name="companionLength">Zero omits the companion; 32 creates the known non-data stub.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task MissingAndStubCompanionsRemainRejected(int companionLength)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(directory.Path, "archive.apk.ngc");
        var companionPath = Path.Combine(directory.Path, "archive.mpk.ngc");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 }, token);
        if (companionLength != 0)
        {
            await File.WriteAllBytesAsync(companionPath, new byte[companionLength], token);
        }
        var entry = new ArchiveEntry { Name = "intro.bik", Size = 3, Offset = 0, InCompanion = true };
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pak, [entry], companionPath);
        var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
        var actual = Assert.Throws<InvalidDataException>(() => archive.OpenRead(entry, token));
        Assert.Equal(expected.Message, actual.Message);
        Assert.Contains("companion-resident", actual.Message);
    }

    /// <summary>A range straddling PAK/PAB is rejected instead of inventing concatenated entry bytes.</summary>
    [Fact]
    public async Task PakBoundaryCrossingDoesNotBecomeAConcatenatedStream()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(directory.Path, "archive.pak.ps2");
        var companionPath = Path.Combine(directory.Path, "archive.pab.ps2");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 }, token);
        await File.WriteAllBytesAsync(companionPath, new byte[40], token);
        var entry = new ArchiveEntry { Name = "crossing.sfd", Offset = 2, Size = 4 };
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pak, [entry], companionPath);
        var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
        var actual = Assert.Throws<InvalidDataException>(() => archive.OpenRead(entry, token));
        Assert.Equal(expected.Message, actual.Message);
        Assert.Contains("outside the container", actual.Message);
    }

    /// <summary>WAD's overloaded flag rejects only the existing named-directory external-reference condition.</summary>
    /// <param name="directoryName">Empty retains the old raw-data case; a directory marks NO_WAD.</param>
    [Theory]
    [InlineData("")]
    [InlineData("gfx")]
    public async Task WadNoWadConditionMatchesLegacyReader(string directoryName)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(directory.Path, "archive.wad");
        await File.WriteAllBytesAsync(path, new byte[] { 51, 52, 53 }, token);
        var entry = new ArchiveEntry
        {
            Name = "intro.vid", Directory = directoryName, Offset = 0, Size = 3,
            IsCompressed = true, CompressedSize = 1
        };
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Wad, [entry], null);
        if (directoryName.Length != 0)
        {
            var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
            var actual = Assert.Throws<InvalidDataException>(() => archive.OpenRead(entry, token));
            Assert.Equal(expected.Message, actual.Message);
            Assert.Contains("NO_WAD", actual.Message);
            return;
        }
        await using var stream = archive.OpenRead(entry, token);
        var actualBytes = new byte[3];
        await stream.ReadExactlyAsync(actualBytes, token);
        Assert.Equal(new byte[] { 51, 52, 53 }, actualBytes);
        Assert.Equal(archive.ReadEntry(entry), actualBytes);
    }

    /// <summary>Compressed PKR streams retain the existing decompressor and reject its declared-size mismatch.</summary>
    /// <param name="declaredLength">The exact decoded length or an intentionally short declaration.</param>
    [Theory]
    [InlineData(4)]
    [InlineData(3)]
    public async Task CompressedPkrFallbackRetainsDecodedBytesAndValidation(int declaredLength)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        using var stored = new MemoryStream();
        await using (var compressor = new ZLibStream(stored, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            await compressor.WriteAsync(new byte[] { 61, 62, 63, 64 }, token);
        }
        var path = Path.Combine(directory.Path, "archive.pkr");
        await File.WriteAllBytesAsync(path, stored.ToArray(), token);
        var entry = new ArchiveEntry
        {
            Name = "intro.sfd", Size = declaredLength, CompressedSize = stored.Length,
            IsCompressed = true, Offset = 0
        };
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pkr, [entry], null);
        if (declaredLength != 4)
        {
            var expected = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(entry));
            var actual = Assert.Throws<InvalidDataException>(() => archive.OpenRead(entry, token));
            Assert.Equal(expected.Message, actual.Message);
            return;
        }
        await using var stream = archive.OpenRead(entry, token);
        var decoded = new byte[4];
        await stream.ReadExactlyAsync(decoded, token);
        Assert.Equal(new byte[] { 61, 62, 63, 64 }, decoded);
        Assert.Equal(archive.ReadEntry(entry), decoded);
    }

    /// <summary>Opening with an already canceled token preserves exact cancellation and leaves the archive usable.</summary>
    [Fact]
    public async Task PreCanceledOpenDoesNotInvalidateArchiveOwner()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await fixture.WriteWadAsync(token, ("intro.vid", new byte[] { 1, 2, 3 }));
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var error = Assert.ThrowsAny<OperationCanceledException>(() => archive.OpenRead(archive.Entries[0], canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, archive.ReadEntry(archive.Entries[0]));
    }

    /// <summary>Original archive-source occurrences and Explore streams remain readable through an independently retained lease after replacement.</summary>
    [Fact]
    public async Task SourceStreamsRetainOccurrenceAndBorrowedLeaseLifetime()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await fixture.WriteWadAsync(token,
            ("video/intro.vid", new byte[] { 31, 32, 33 }),
            ("video/intro.vid", new byte[] { 41, 42, 43 }));
        await using var session = new BrowserSession();
        var owner = new ExploreArchiveSource(path);
        await session.ReplaceAsync(owner, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = owner.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var secondSource = new ArchiveAssetSource(backend, backend.Entries[1]);
        await using (var stream = secondSource.OpenRead(token))
        {
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
            Assert.True(lease.Snapshot.CancellationToken.IsCancellationRequested);
            var bytes = new byte[3];
            await stream.ReadExactlyAsync(bytes, token);
            Assert.Equal(new byte[] { 41, 42, 43 }, bytes);
            Assert.True(owner.Owns(secondSource));
            // Shared path-only lookup intentionally retains the existing first occurrence.
            await using var first = await owner.OpenReadAsync(new AssetReference(owner.Id, "video/intro.vid"), token);
            await first.ReadExactlyAsync(bytes, token);
            Assert.Equal(new byte[] { 31, 32, 33 }, bytes);
        }
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => owner.BorrowLegacyBackend());
    }
}
