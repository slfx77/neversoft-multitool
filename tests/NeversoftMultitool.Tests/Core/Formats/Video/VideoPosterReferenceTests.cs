using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks that presentation paths cannot redirect thumbnail reads to a different operation entry.</summary>
public sealed class VideoPosterReferenceTests
{
    /// <summary>Loose-file admission verifies the physical path against the retained root and browser-relative path.</summary>
    [Fact]
    public async Task LooseReferencesRequireTheActualFileWithinTheSource()
    {
        await using var fixture = new Vid1CachedPosterFixture();
        var asset = new FileSystemAssetSource(fixture.InputPath);
        Assert.Equal(fixture.Reference, VideoPosterReference.TryCreate(fixture.Source, asset, "./atvi.vid"));
        Assert.Null(VideoPosterReference.TryCreate(fixture.Source, asset, "other.vid"));
        Assert.Null(VideoPosterReference.TryCreate(fixture.Source, asset, "../atvi.vid"));
        Assert.Null(VideoPosterReference.TryCreate(fixture.Source, asset, ""));
        var outside = new FileSystemAssetSource(Path.Combine(fixture.CachePath, "atvi.vid"));
        Assert.Null(VideoPosterReference.TryCreate(fixture.Source, outside, "atvi.vid"));
    }

    /// <summary>Opening the same archive pathname twice does not make the original entry owned by the other snapshot.</summary>
    [Fact]
    public async Task ArchiveReferencesRejectOtherOwnersAndMisleadingPaths()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("movies/atvi.vid", [1, 2, 3]));
        await using var source = new ExploreArchiveSource(path);
        await using var other = new ExploreArchiveSource(path);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var entry = Assert.Single(backend.Entries);
        var asset = new ArchiveAssetSource(backend, entry);
        var reference = VideoPosterReference.TryCreate(source, asset, "movies\\atvi.vid");
        Assert.NotNull(reference);
        Assert.NotNull(reference.OccurrenceId);
        Assert.Equal("movies/atvi.vid", reference.Path);
        Assert.Null(VideoPosterReference.TryCreate(other, asset, reference.Path));
        Assert.Null(VideoPosterReference.TryCreate(source, asset, "atvi.vid"));
        await using var folder = new FolderAssetSource(fixture.DirectoryPath);
        Assert.Null(VideoPosterReference.TryCreate(folder, asset, reference.Path));
        Assert.Null(VideoPosterReference.TryCreate(source, new FileSystemAssetSource(path), reference.Path));
    }
}
