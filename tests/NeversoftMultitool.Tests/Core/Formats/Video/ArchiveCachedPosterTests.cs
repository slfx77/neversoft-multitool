using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises original archive occurrences through the browser's portable reference adapter and real poster decoders.</summary>
public sealed class ArchiveCachedPosterTests
{
    /// <summary>Duplicate paths keep separate cache identities, and a malformed first entry cannot replace a valid later entry.</summary>
    [Fact]
    public async Task DuplicateVidEntriesDecodeAndCacheTheirOriginalOccurrences()
    {
        using var archive = new ExploreArchiveOwnershipFixture();
        await using var storage = new Vid1CachedPosterFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await archive.WriteWadAsync(token,
            ("movies/atvi.vid", [80, 75, 3, 4]),
            ("movies/atvi.vid", Vid1PosterOptionsFixture.CreateVideo()),
            ("movies/atvi.vid", Vid1PosterOptionsFixture.CreateVideo()));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var options = Vid1PosterOptionsFixture.Options();
        var references = backend.Entries.Reverse().Select(entry => VideoPosterReference.TryCreate(source,
            new ArchiveAssetSource(backend, entry), entry.FullName)).ToArray();
        Assert.All(references, reference => Assert.NotNull(reference));
        Assert.Equal(3, references.Distinct().Count());
        foreach (var reference in references.Take(2))
        {
            var image = await Vid1CachedPoster.ReadAsync(source, reference!, "atvi.vid", 7, options,
                storage.Cache, token);
            Assert.NotNull(image);
            Vid1PosterOptionsFixture.AssertColor(image, 130, 130, 130);
        }
        Assert.Equal(2, storage.StoredPosters());
        await Assert.ThrowsAsync<NotSupportedException>(() => Vid1CachedPoster.ReadAsync(source, references[2]!,
            "atvi.vid", 7, options, storage.Cache, token).AsTask());
        Assert.Equal(2, storage.StoredPosters());
        var again = await Vid1CachedPoster.ReadAsync(source, references[0]!, "atvi.vid", 7, options,
            storage.Cache, token);
        Assert.NotNull(again);
        Vid1PosterOptionsFixture.AssertColor(again, 130, 130, 130);
        Assert.Equal(2, storage.StoredPosters());
    }

    /// <summary>The STR adapter decodes exact same-path entries to independently specified colors.</summary>
    [Fact]
    public async Task DuplicateStrEntriesProduceTheirOwnPixels()
    {
        using var archive = new ExploreArchiveOwnershipFixture();
        await using var storage = new Vid1CachedPosterFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await archive.WriteWadAsync(token,
            ("intro.str", StrPosterFixture.Video()),
            ("intro.str", StrPosterFixture.Video(brightOrdinal: -1)));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        for (var index = 0; index < backend.Entries.Count; index++)
        {
            var entry = backend.Entries[index];
            var reference = VideoPosterReference.TryCreate(source, new ArchiveAssetSource(backend, entry), entry.FullName);
            Assert.NotNull(reference);
            var image = await StrCachedPoster.ReadAsync(source, reference, "intro.str", 7, storage.Cache, token);
            Assert.NotNull(image);
            var color = index == 0 ? (byte)160 : (byte)128;
            Vid1PosterOptionsFixture.AssertColor(image, color, color, color);
        }
        Assert.Equal(2, storage.StoredPosters());
    }

    /// <summary>A replaced browser source cancels a queued poster while the retained lease still protects the original archive.</summary>
    [Fact]
    public async Task ReplacedSourceCancelsPosterWithoutUsingTheNewSource()
    {
        using var archive = new ExploreArchiveOwnershipFixture();
        await using var storage = new Vid1CachedPosterFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await archive.WriteWadAsync(token, ("atvi.vid", Vid1PosterOptionsFixture.CreateVideo()));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var entry = Assert.Single(backend.Entries);
        var reference = VideoPosterReference.TryCreate(source, new ArchiveAssetSource(backend, entry), entry.FullName);
        Assert.NotNull(reference);
        await session.ReplaceAsync(new FolderAssetSource(archive.DirectoryPath), token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Vid1CachedPoster.ReadAsync(source,
            reference, "atvi.vid", 7, Vid1PosterOptionsFixture.Options(), storage.Cache,
            lease.Snapshot.CancellationToken).AsTask());
        Assert.Equal(lease.Snapshot.CancellationToken, error.CancellationToken);
        Assert.Equal(0, storage.StoredPosters());
        await using (var retained = await source.OpenReadAsync(reference, token))
            Assert.Equal((int)'V', retained.ReadByte());
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
    }
}
