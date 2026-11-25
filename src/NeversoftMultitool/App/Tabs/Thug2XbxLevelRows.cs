// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Binds authored THUG2 parks to their scanned scene without replacing preview or export sources.</summary>
internal static class Thug2XbxLevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    /// <summary>Names available park scenes and leaves their owned skies and alternate copies in Models.</summary>
    /// <param name="rows">The unchanged rows from this single file or folder scan.</param>
    /// <param name="token">Cancels discovery and binding before the scan is published.</param>
    internal static void Apply(IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        var installations = new Dictionary<string, Dictionary<string, List<MeshFileEntry>>>(Paths);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Format is not ("Xbox (THUG2)" or "PC (THUG2)") ||
                row.Source.FileSystemPath is not { } path ||
                !(path.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith(".scn.wpc", StringComparison.OrdinalIgnoreCase))) continue;
            if (Thug2XbxParkCatalog.FindManifest(path) is not { } manifest ||
                Thug2XbxParkCatalog.FindDataDirectory(manifest) is not { } data) continue;
            if (!installations.TryGetValue(data, out var catalogs))
                installations.Add(data, catalogs = new Dictionary<string, List<MeshFileEntry>>(Paths));
            if (!catalogs.TryGetValue(manifest, out var members)) catalogs.Add(manifest, members = []);
            members.Add(row);
        }

        foreach (var (data, catalogs) in installations)
        {
            token.ThrowIfCancellationRequested();
            var preferred = Thug2XbxParkCatalog.FindManifest(data);
            var parks = new List<Thug2XbxParkCatalog.Park>();
            foreach (var manifest in catalogs.Keys.OrderBy(path => Paths.Equals(path, preferred) ? 0 : 1)
                         .ThenBy(path => path, Paths))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    parks.AddRange(Thug2XbxParkCatalog.Read(manifest, token));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // A missing or unreadable menu never hides independently parsed scenes.
                }
            }
            Bind(catalogs.Values.SelectMany(static members => members), parks, token);
        }
    }

    /// <summary>Prefers the catalog's direct scene only when it is part of this scan; PRE-only scans stay usable.</summary>
    /// <param name="rows">Only scanned scene rows from the same physical installation.</param>
    /// <param name="parks">Direct and extracted catalogs in their source preference order.</param>
    /// <param name="token">Cancels before any subsequent row mutation.</param>
    private static void Bind(IEnumerable<MeshFileEntry> rows, IEnumerable<Thug2XbxParkCatalog.Park> parks,
        CancellationToken token)
    {
        var byPath = rows.ToLookup(row => Path.GetFullPath(row.Source.FileSystemPath!), Paths);
        var represented = new HashSet<string>(Paths);
        foreach (var group in parks.GroupBy(static park => park.LevelStem, Paths))
        {
            token.ThrowIfCancellationRequested();
            var selected = group.FirstOrDefault(park => byPath.Contains(park.ScenePath));
            if (selected is null) continue;
            foreach (var row in byPath[selected.ScenePath])
            {
                token.ThrowIfCancellationRequested();
                row.Thug2XbxPark = selected;
                row.IsThug2XbxParkComponent = false;
            }
            foreach (var park in group)
            {
                token.ThrowIfCancellationRequested();
                if (!Paths.Equals(park.ScenePath, selected.ScenePath)) represented.Add(park.ScenePath);
                if (park.SkyScenePath is { } sky) represented.Add(sky);
            }
        }
        foreach (var path in represented)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in byPath[path])
            {
                token.ThrowIfCancellationRequested();
                if (row.Thug2XbxPark is null) row.IsThug2XbxParkComponent = true;
            }
        }
    }
}
