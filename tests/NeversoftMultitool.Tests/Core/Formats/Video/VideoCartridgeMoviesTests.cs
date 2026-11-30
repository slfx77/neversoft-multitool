// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

public sealed class VideoCartridgeMoviesTests(TestPaths paths)
{
    [Fact]
    public async Task MalformedCartridgeLeavesLooseMovieVisible()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var movie = Path.Combine(directory.Path, "movie.bik");
        await File.WriteAllBytesAsync(movie, "BIKi"u8.ToArray(), token);
        await File.WriteAllBytesAsync(Path.Combine(directory.Path, "bad.nds"), new byte[8], token);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(directory.Path), token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var (loose, archived) = VideoCartridgeMovies.ReadFolder(directory.Path, owner, token);
        owner.CompleteScan();

        Assert.Equal(movie, Assert.Single(loose));
        Assert.Empty(archived);
    }

    [CorpusFact]
    public async Task ProvingGroundFolderRetainsTheSameSixteenMoviesAsTheCartridge()
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Proving Ground (2007-8-13, DS - Final)",
            "Tony Hawk's Proving Ground (USA).nds");
        Assert.SkipWhen(cartridge is null, "The original DS cartridge is unavailable.");
        var directory = Path.GetDirectoryName(cartridge)!;
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        var folder = new FolderAssetSource(directory);
        await session.ReplaceAsync(folder, token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var (_, movies) = VideoCartridgeMovies.ReadFolder(directory, owner, token);
        owner.CompleteScan();
        Assert.Equal(16, movies.Count);

        await using var direct = new ExploreArchiveSource(cartridge);
        var backend = direct.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var originals = backend.Entries.Where(entry => entry.Name.EndsWith(".bik", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        Assert.Equal(originals.Count, movies.Count);
        foreach (var movie in movies)
        {
            var relativePath = VideoCartridgeMovies.RelativePath(folder, movie);
            var original = new ArchiveAssetSource(backend, originals[movie.Entry.FullName]);
            Assert.Equal($"{Path.GetFileName(cartridge)}/{original.Entry.FullName}", relativePath);
            Assert.Equal(direct.GetReference(original), VideoPosterReference.TryCreate(folder, movie, relativePath, owner));
            Assert.Null(VideoPosterReference.TryCreate(folder, original, relativePath, owner));
        }

        await using var job = owner.AcquireLease();
        await session.ReplaceAsync(new FolderAssetSource(directory), token);
        await owner.DisposeAsync();
        using var video = movies[0].OpenRead(token);
        var header = new byte[4];
        await video.ReadExactlyAsync(header, token);
        Assert.True(FfmpegVideoFormats.IsBink(header));
    }
}
