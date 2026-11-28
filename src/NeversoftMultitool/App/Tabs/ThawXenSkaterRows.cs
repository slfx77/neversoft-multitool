// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

internal static class ThawXenSkaterRows
{
    internal static MeshFileEntry Create(ThawXenSkaterCatalog catalog, ThawXenSkaterCatalog.Entry actor,
        string folder, AssetSource? member = null)
    {
        var path = catalog.ProfilePath;
        var relative = Path.GetRelativePath(folder, path);
        if (member is null && (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)))
        {
            // Selecting the data directory retains the actor's actual skin within that gallery source.
            path = actor.Parts[0].SkinPath;
            relative = Path.GetRelativePath(folder, path);
        }
        var source = member ?? new FileSystemAssetSource(path);
        var suffix = "::skaters/" + actor.Id;
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = source.DisplayName + suffix,
            RelativePath = (member?.EntryName ?? relative) + suffix,
            Format = "THAW Xbox 360 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = source,
            ThawXenSkater = actor
        };
    }

    internal static IEnumerable<MeshFileEntry> Scan(IEnumerable<string> candidates, string folder, CancellationToken token)
    {
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in candidates.Prepend(folder))
        {
            token.ThrowIfCancellationRequested();
            if (ThawXenSkaterCatalog.FindProfilePath(path, token) is not { } profile || !profiles.Add(profile)
                || ThawXenSkaterCatalog.Find(profile, token) is not { } catalog)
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
