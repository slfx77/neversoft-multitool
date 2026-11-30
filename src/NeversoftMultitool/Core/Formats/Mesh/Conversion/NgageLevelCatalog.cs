// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The authored level regions inside an original N-Gage data archive.</summary>
internal static class NgageLevelCatalog
{
    internal static bool IsArchiveName(string name) =>
        name.Equals("game_data.dz", StringComparison.OrdinalIgnoreCase);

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
