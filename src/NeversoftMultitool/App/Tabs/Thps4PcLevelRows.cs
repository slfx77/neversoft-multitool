// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Names the already parsed main scenes using their own THPS4 Windows installation's park manifest.</summary>
internal static class Thps4PcLevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static void Apply(IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        var installations = new Dictionary<string, List<MeshFileEntry>>(Paths);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Format != "PC (THPS4)" || row.Source.FileSystemPath is not { } path ||
                !row.FileName.EndsWith(Thps4PcDatSceneFile.SceneSuffix, StringComparison.OrdinalIgnoreCase))
                continue;

            // The same folder scan can contain multiple games, copies of an install, or a single park.
            var levels = new FileInfo(path).Directory?.Parent;
            if (levels?.Parent is not { } data || !Paths.Equals(levels.Name, "levels")) continue;
            if (!installations.TryGetValue(data.FullName, out var members))
                installations.Add(data.FullName, members = []);
            members.Add(row);
        }

        foreach (var (data, members) in installations)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (Thps4PcParkCatalog.FindManifest(data) is { } manifest)
                    ApplyCatalog(Thps4PcParkCatalog.Read(manifest, token), members, token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // An unreadable catalog leaves its independently parsed scenes available.
            }
        }
    }

    private static void ApplyCatalog(IReadOnlyList<Thps4PcParkCatalog.Park> parks, List<MeshFileEntry> members,
        CancellationToken token)
    {
        if (parks.Count == 0) return;
        var mains = parks.ToDictionary(park => park.ScenePath, Paths);
        var components = new HashSet<string>(Paths);
        foreach (var park in parks)
        {
            if (park.SkyScenePath is { } sky) components.Add(sky);
            if (park.OuterShellScenePath is { } shell) components.Add(shell);
        }

        foreach (var row in members)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(row.Source.FileSystemPath!);
            if (mains.TryGetValue(path, out var park))
            {
                row.Thps4PcPark = park;
                if (park.ArtworkPath is { } artwork)
                    row.Thps4PcLoadingArtwork = new FileSystemAssetSource(artwork);
            }
            else
            {
                row.IsThps4PcParkComponent = components.Contains(path) || IsUnusedRetailSky(path);
            }
        }
    }

    // These two original sky scenes are present under levels but unused by any shipping park.
    private static bool IsUnusedRetailSky(string path)
    {
        var directory = Path.GetFileName(Path.GetDirectoryName(path));
        return (Paths.Equals(directory, "Can_Sky") || Paths.Equals(directory, "Pink_Sky")) &&
               Paths.Equals(Path.GetFileName(path), directory + Thps4PcDatSceneFile.SceneSuffix);
    }
}
