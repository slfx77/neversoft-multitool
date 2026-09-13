using Slfx77.Multitool.Media.Video;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises real loose-file hashing, persistent hits and successful decode despite optional storage failures.</summary>
public sealed class Vid1CachedPosterTests
{
    /// <summary>Checks a real full-identity disk hit is returned independently of source handles and cache-owned memory.</summary>
    [Fact]
    public async Task ExistingExactKeyReturnsOwnedCachedPixels()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var options = Vid1PosterOptionsFixture.Options();
        var content = await File.ReadAllBytesAsync(fixture.InputPath, TestContext.Current.CancellationToken);
        var key = VideoPosterCacheIdentity.Create(fixture.Reference, "atvi.vid", SHA256.HashData(content), 7, 7, Vid1CachedPoster.CreatePolicy(options));
        var cached = new DecodedImage(1, 1, new byte[] { 3, 5, 7, 255 });
        var storage = fixture.Cache.TryOpen(TestContext.Current.CancellationToken);
        Assert.NotNull(storage);
        Assert.True(storage.TryStore(key, cached, TestContext.Current.CancellationToken));

        var result = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, options,
            fixture.Cache, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(new byte[] { 3, 5, 7, 255 }, result.Pixels.ToArray());
        Assert.Equal(1, result.Width);
        storage.Clear(TestContext.Current.CancellationToken);
        File.Delete(fixture.InputPath);
        Assert.Equal(new byte[] { 3, 5, 7, 255 }, result.Pixels.ToArray());
    }

    /// <summary>Checks changed content invalidates persistence even when path, length and timestamp are retained.</summary>
    [Fact]
    public async Task SameLengthAndTimestampReplacementCreatesDistinctEntry()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var options = Vid1PosterOptionsFixture.Options();
        var originalTime = File.GetLastWriteTimeUtc(fixture.InputPath);
        var first = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, options,
            fixture.Cache, TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.Equal(1, fixture.StoredPosters());
        var bytes = await File.ReadAllBytesAsync(fixture.InputPath, TestContext.Current.CancellationToken);
        bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(fixture.InputPath, bytes, TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(fixture.InputPath, originalTime);

        var second = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, options,
            fixture.Cache, TestContext.Current.CancellationToken);

        Assert.NotNull(second);
        Vid1PosterOptionsFixture.AssertColor(second, 130, 130, 130);
        Assert.Equal(2, fixture.StoredPosters());
    }

    /// <summary>Checks distinct effective options produce distinct stored colors and the same options retrieve the original result.</summary>
    [Fact]
    public async Task PixelOptionsInvalidateStorageAndRemainAppliedToDecoding()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var gray = Vid1PosterOptionsFixture.Options(128);
        var purple = Vid1PosterOptionsFixture.Options(200);
        var first = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, gray,
            fixture.Cache, TestContext.Current.CancellationToken);
        var second = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, purple,
            fixture.Cache, TestContext.Current.CancellationToken);
        var again = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7, gray,
            fixture.Cache, TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(again);
        Vid1PosterOptionsFixture.AssertColor(first, 130, 130, 130);
        Vid1PosterOptionsFixture.AssertColor(second, 255, 128, 255);
        Vid1PosterOptionsFixture.AssertColor(again, 130, 130, 130);
        Assert.Equal(2, fixture.StoredPosters());
    }

    /// <summary>Checks initialization failure in optional cache storage preserves successfully decoded pixels.</summary>
    [Fact]
    public async Task UnavailableCacheDoesNotDiscardDecodedPoster()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var cache = fixture.UnavailableCache();

        var result = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7,
            Vid1PosterOptionsFixture.Options(), cache, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Vid1PosterOptionsFixture.AssertColor(result, 130, 130, 130);
        Assert.NotNull(cache.LastError);
    }

    /// <summary>Checks a canceled request never opens missing source input or creates cache storage.</summary>
    [Fact]
    public async Task CancellationWinsBeforeSourceAndCacheAccess()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Vid1CachedPoster.ReadAsync(
            fixture.Source, new AssetReference(fixture.Source.Id, "missing.vid"), "missing.vid", 7,
            Vid1PosterOptionsFixture.Options(), fixture.Cache, cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(Directory.Exists(fixture.CachePath));
    }

    /// <summary>Checks source mismatches and unsupported loose inputs fail explicitly without populating the cache.</summary>
    [Fact]
    public async Task WrongSourceAndArchivePayloadAreRejected()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var options = Vid1PosterOptionsFixture.Options();
        await Assert.ThrowsAsync<ArgumentException>(() => Vid1CachedPoster.ReadAsync(fixture.Source,
            new AssetReference("unrelated-source", "atvi.vid"), "atvi.vid", 7, options, fixture.Cache,
            TestContext.Current.CancellationToken).AsTask());
        await File.WriteAllBytesAsync(fixture.InputPath, new byte[] { (byte)'P', (byte)'K', 3, 4 },
            TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<NotSupportedException>(() => Vid1CachedPoster.ReadAsync(fixture.Source,
            fixture.Reference, "atvi.vid", 7, options, fixture.Cache, TestContext.Current.CancellationToken).AsTask());
        Assert.False(Directory.Exists(fixture.CachePath));
    }
}
