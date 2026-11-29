// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Named original Project 8 outfits alongside the install's unchanged raw model rows.</summary>
internal static class P8SkaterRows
{
    internal static bool IsProfilePackage(string name) =>
        name.Equals("qb.pak.ps3", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("qb.pak.xen", StringComparison.OrdinalIgnoreCase);

    internal static MeshFileEntry Create(P8SkaterCatalog catalog, P8SkaterCatalog.Entry actor,
        string folder, AssetSource? member = null)
    {
        var source = member ?? new FileSystemAssetSource(catalog.ProfilePath);
        var relative = member?.EntryName ?? Path.GetRelativePath(folder, catalog.ProfilePath);
        var suffix = "::skaters/" + actor.Id;
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = source.DisplayName + suffix,
            RelativePath = relative + suffix,
            Format = catalog.IsXbox360 ? "Project 8 Xbox 360 Skater" : "Project 8 PS3 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = source,
            P8Skater = actor
        };
    }

    internal static IEnumerable<MeshFileEntry> Scan(IEnumerable<string> candidates, string folder, CancellationToken token)
    {
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in candidates.Prepend(folder))
        {
            token.ThrowIfCancellationRequested();
            if (P8SkaterCatalog.FindProfilePath(path, token) is not { } profile || !profiles.Add(profile) ||
                P8SkaterCatalog.Find(profile, token) is not { } catalog)
            {
                continue;
            }
            foreach (var actor in catalog.Entries)
            {
                yield return Create(catalog, actor, folder);
            }
        }
    }
}
