using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Owns disposable loose files and dedicated cache storage under the repository's TestOutput directory.</summary>
internal sealed class Vid1CachedPosterFixture : IAsyncDisposable
{
    private readonly string _directory;

    /// <summary>Creates isolated synthetic input and cache locations without using private corpus data.</summary>
    internal Vid1CachedPosterFixture()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        _directory = Path.Combine(repository.FullName, "TestOutput", "vid1-cached-poster-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_directory, "source"));
        Source = new FolderAssetSource(Path.Combine(_directory, "source"));
        CachePath = Path.Combine(_directory, "cache");
        Cache = new ApplicationThumbnailCache("NmtPosterTests", CachePath);
        Reference = new AssetReference(Source.Id, "atvi.vid");
        InputPath = Path.Combine(_directory, "source", "atvi.vid");
        File.WriteAllBytes(InputPath, Vid1PosterOptionsFixture.CreateVideo());
    }

    /// <summary>The owned loose source.</summary>
    internal FolderAssetSource Source { get; }
    /// <summary>The default exact file occurrence.</summary>
    internal AssetReference Reference { get; }
    /// <summary>The physical input file used for controlled replacement.</summary>
    internal string InputPath { get; }
    /// <summary>The dedicated optional cache owner.</summary>
    internal ApplicationThumbnailCache Cache { get; }
    /// <summary>The cache directory, initially absent.</summary>
    internal string CachePath { get; }

    /// <summary>Creates an unavailable cache location by occupying its intended directory with a regular file.</summary>
    /// <returns>A cache whose initialization must fail without preventing decoding.</returns>
    internal ApplicationThumbnailCache UnavailableCache()
    {
        var path = Path.Combine(_directory, "blocked-cache");
        File.WriteAllText(path, "This is a file, not a directory.");
        return new ApplicationThumbnailCache("NmtPosterTests", path);
    }

    /// <summary>Counts only committed thumbnail entries, excluding cache metadata and lease files.</summary>
    /// <returns>The number of cached pixel entries.</returns>
    internal int StoredPosters() => Directory.Exists(CachePath)
        ? Directory.EnumerateFiles(CachePath, "*.thumb", SearchOption.AllDirectories).Count() : 0;

    /// <summary>Retires the source and removes only this fixture's uniquely owned output directory.</summary>
    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }
}
