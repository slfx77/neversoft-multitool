// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Discovers original Bink members on DS cartridges beneath the selected video folder.</summary>
internal static class VideoCartridgeMovies
{
    internal static (IReadOnlyList<string> Loose, IReadOnlyList<ArchiveAssetSource> Archived) ReadFolder(
        string root, ExploreSourceLifetime owner, CancellationToken token)
    {
        owner.ValidateScanSource(root, directory: true);
        var movies = new List<ArchiveAssetSource>();
        var loose = LooseVideoDiscovery.FindVideoFiles(root, CollectCartridgeMovies(), token).ToArray();
        return (loose, movies);

        IEnumerable<string> CollectCartridgeMovies()
        {
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                if (!OrdinalFileName.HasExtension(path, ".nds"))
                {
                    yield return path;
                    continue;
                }

                if (owner.OpenFolderArchive(path, token, ".nds", ArchiveAssetType.Nds) is not { } cartridge)
                {
                    continue;
                }

                foreach (var entry in cartridge.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (OrdinalFileName.HasExtension(entry.Name, ".bik"))
                    {
                        movies.Add(new ArchiveAssetSource(cartridge, entry));
                    }
                }
            }
        }
    }

    internal static string RelativePath(IAssetSource folder, ArchiveAssetSource movie)
    {
        var cartridge = Path.GetRelativePath(new Uri(folder.Id).LocalPath, movie.Backend.ArchivePath);
        return AssetPath.Normalize(Path.Combine(cartridge, movie.Entry.FullName));
    }
}
