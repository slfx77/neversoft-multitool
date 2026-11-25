// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Projects the game's resolved shop appearances into the Models gallery.</summary>
internal static class Thps4PcSkaterRows
{
    internal static MeshFileEntry Create(Thps4PcSkaterCatalog catalog, Thps4PcSkaterCatalog.Entry actor, string folder)
    {
        var source = new FileSystemAssetSource(catalog.ProfilePath);
        var suffix = "::skaters/" + actor.Id;
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = catalog.ProfilePath + suffix,
            RelativePath = Path.GetRelativePath(folder, catalog.ProfilePath) + suffix,
            Format = "THPS4 Windows Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = source,
            Thps4PcSkater = actor
        };
    }
}
