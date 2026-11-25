// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

internal static class Thug2XbxSkaterRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static bool IsPackage(string path) => Names.Equals(Path.GetFileName(path), "qb_scripts.prx");

    internal static bool IsLooseProfile(string path, string name) =>
        Names.Equals(name, "skater_profile.qb") && Names.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "skater");

    internal static IEnumerable<MeshFileEntry> Scan(IEnumerable<string> candidates, string folder, CancellationToken token)
    {
        var installations = new HashSet<string>(OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal);
        // Prefer an installed loose profile, then an extracted one, then the original PRX.
        foreach (var file in candidates.OrderBy(SourcePriority).ThenBy(path => path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (Thug2XbxSkaterCatalog.Read(file, token) is not { } catalog || !installations.Add(catalog.DataDirectory))
            {
                continue;
            }
            foreach (var actor in catalog.FixedSkaters)
            {
                yield return Create(catalog, actor, folder);
            }
        }
    }

    private static int SourcePriority(string path)
    {
        if (IsPackage(path))
        {
            return 2;
        }
        return Names.Equals(new FileInfo(path).Directory?.Parent?.Parent?.Parent?.Name, "qb_scripts") ? 1 : 0;
    }

    internal static MeshFileEntry Create(Thug2XbxSkaterCatalog catalog, Thug2XbxSkaterRoster.Profile actor,
        string folder, AssetSource? member = null)
    {
        var source = member ?? new FileSystemAssetSource(catalog.PhysicalSource);
        var suffix = "::skaters/" + actor.Id;
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = catalog.ProfileSource + suffix,
            RelativePath = (member?.EntryName ?? Path.GetRelativePath(folder, catalog.PhysicalSource)) + suffix,
            Format = "THUG2 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = source,
            Thug2Skater = new(catalog, actor)
        };
    }
}
