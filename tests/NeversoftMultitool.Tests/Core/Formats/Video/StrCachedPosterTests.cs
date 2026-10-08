using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises STR and VID1 through the same real persistent cache owner.</summary>
public sealed class StrCachedPosterTests
{
    /// <summary>Both managed adapters populate independent full identities while sharing one cache and output contract.</summary>
    [Fact]
    public async Task StrAndVid1ShareStorageWithoutSharingPixels()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var path = Path.Combine(Path.GetDirectoryName(fixture.InputPath)!, "intro.str");
        await File.WriteAllBytesAsync(path, StrPosterFixture.Video(), TestContext.Current.CancellationToken);
        var reference = new AssetReference(fixture.Source.Id, "intro.str");
        var str = await StrCachedPoster.ReadAsync(fixture.Source, reference, "intro.str", 7, fixture.Cache,
            TestContext.Current.CancellationToken);
        var vid = await Vid1CachedPoster.ReadAsync(fixture.Source, fixture.Reference, "atvi.vid", 7,
            Vid1PosterOptionsFixture.Options(), fixture.Cache, TestContext.Current.CancellationToken);
        Assert.NotNull(str);
        Assert.NotNull(vid);
        Vid1PosterOptionsFixture.AssertColor(str, 160, 160, 160);
        Vid1PosterOptionsFixture.AssertColor(vid, 130, 130, 130);
        Assert.Equal(2, fixture.StoredPosters());
        var again = await StrCachedPoster.ReadAsync(fixture.Source, reference, "intro.str", 7, fixture.Cache,
            TestContext.Current.CancellationToken);
        Assert.NotNull(again);
        Assert.Equal(str.Pixels.ToArray(), again.Pixels.ToArray());
        Assert.Equal(2, fixture.StoredPosters());
    }

    /// <summary>Unsupported selected MDEC revisions remain errors and never create cached black artwork.</summary>
    [Fact]
    public async Task InvalidSelectedFrameIsNotPersisted()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var path = Path.Combine(Path.GetDirectoryName(fixture.InputPath)!, "intro.str");
        await File.WriteAllBytesAsync(path, StrPosterFixture.Video(corruptOrdinal: 2), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => StrCachedPoster.ReadAsync(fixture.Source,
            new AssetReference(fixture.Source.Id, "intro.str"), "intro.str", 7, fixture.Cache,
            TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, fixture.StoredPosters());
    }

    /// <summary>Optional storage failure leaves the STR frame available to the requesting native tile.</summary>
    [Fact]
    public async Task UnavailableStoragePreservesStrictPoster()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var path = Path.Combine(Path.GetDirectoryName(fixture.InputPath)!, "intro.str");
        await File.WriteAllBytesAsync(path, StrPosterFixture.Video(), TestContext.Current.CancellationToken);
        var unavailable = fixture.UnavailableCache();
        var result = await StrCachedPoster.ReadAsync(fixture.Source, new AssetReference(fixture.Source.Id, "intro.str"),
            "intro.str", 7, unavailable, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Vid1PosterOptionsFixture.AssertColor(result, 160, 160, 160);
        Assert.NotNull(unavailable.LastError);
    }
}
