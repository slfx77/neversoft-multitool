// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The authored level regions inside an original N-Gage data archive.</summary>
internal static class NgageLevelCatalog
{
    internal static bool IsArchiveName(string name) =>
        name.Equals("game_data.dz", StringComparison.OrdinalIgnoreCase);

    /// <summary>Recognizes the original game container from two of its authored region registrations.</summary>
    internal static async Task<bool> MatchesRetailSourceAsync(BrowserSnapshot snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var owner = new ExploreSourceLifetime(snapshot);
        var archive = snapshot.Source switch
        {
            ExploreArchiveSource source when IsArchiveName(source.DisplayName) => owner.BorrowArchive(),
            FolderAssetSource folder when NgageSkaterCatalog.FindArchivePath(new Uri(folder.Id).LocalPath) is { } path =>
                owner.OpenFolderArchive(path, token, ".dz", ArchiveAssetType.Dtrz),
            _ => null
        };
        return archive is { Type: ArchiveAssetType.Dtrz } &&
            HasRegisteredRegion(archive, "SkBurn.psx", token) && HasRegisteredRegion(archive, "SkRos.psx", token);
    }

    private static bool HasRegisteredRegion(ArchiveAssetBackend archive, string name, CancellationToken token)
    {
        var matches = archive.FindAllByName(name)
            .Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches is [var member] && member.Size is > 0 and <= NgageStartupScene.MaxResourceBytes &&
            NgageStartupScene.IsRegisteredRegion(new ArchiveAssetSource(archive, member), token);
    }

    internal static IEnumerable<ArchiveAssetSource> ReadFolderArchive(string path, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return IsArchiveName(Path.GetFileName(path)) &&
               owner.OpenFolderArchive(path, token, ".dz", ArchiveAssetType.Dtrz) is { } archive
            ? ReadArchive(archive, token) : [];
    }

    internal static IEnumerable<ArchiveAssetSource> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Dtrz)
            yield break;

        foreach (var member in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (member.Size is <= 0 or > NgageStartupScene.MaxResourceBytes ||
                !member.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase))
                continue;

            var source = new ArchiveAssetSource(archive, member);
            if (NgageStartupScene.IsRegisteredRegion(source, token))
                yield return source;
        }
    }
}
