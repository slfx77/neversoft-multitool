// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool;

/// <summary>Shares a single retained disc across park and skater rows from one installation.</summary>
internal sealed class ThpsPsxInstallDiscs(ExploreSourceLifetime owner, CancellationToken token)
{
    private readonly Dictionary<string, ArchiveAssetBackend?> _discs = new(StringComparer.OrdinalIgnoreCase);

    internal ArchiveAssetBackend? Open(string install)
    {
        if (_discs.TryGetValue(install, out var disc)) return disc;
        var path = FileSystemAssetSource.FindRelativeFile(install, ThpsPsxLevelInstall.DiscName);
        disc = path is null ? null : owner.OpenFolderArchive(path, token, ".wad", ArchiveAssetType.Wad);
        _discs.Add(install, disc);
        return disc;
    }
}
