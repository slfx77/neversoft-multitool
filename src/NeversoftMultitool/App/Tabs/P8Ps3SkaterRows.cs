// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Named original Project 8 outfits alongside the install's unchanged raw model rows.</summary>
internal static class P8Ps3SkaterRows
{
    internal static MeshFileEntry Create(P8Ps3SkaterCatalog catalog, P8Ps3SkaterCatalog.Entry actor,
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
            Format = "Project 8 PS3 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = source,
            P8Ps3Skater = actor
        };
    }

    internal static IEnumerable<MeshFileEntry> Scan(IEnumerable<string> candidates, string folder, CancellationToken token)
    {
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in candidates.Prepend(folder))
        {
            token.ThrowIfCancellationRequested();
            if (P8Ps3SkaterCatalog.FindProfilePath(path, token) is not { } profile || !profiles.Add(profile) ||
                P8Ps3SkaterCatalog.Find(profile, token) is not { } catalog)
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
