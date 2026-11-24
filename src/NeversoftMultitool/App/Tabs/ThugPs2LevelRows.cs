// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using Park = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.ThugPs2ParkCatalog.Park;

namespace NeversoftMultitool;

/// <summary>Joins the original Underground park catalog to the corresponding scanned GEOM occurrences.</summary>
internal static class ThugPs2LevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static bool IsDiscPath(string path) =>
        Paths.Equals(Path.GetFileName(path), "SKATE5.WAD") &&
        !Paths.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "MTX");

    internal static void ApplySingle(MeshFileEntry entry, CancellationToken token)
    {
        if (!entry.IsPs2Geom) return;
        if (entry.Source is ArchiveAssetSource archived)
            ApplyArchive(archived.Backend, [entry], token);
        else if (LooseInstall(entry) is { } install)
            Bind([entry], ThugPs2ParkCatalog.ReadLoose(install, token), token);
    }

    internal static void ApplyArchive(ArchiveAssetBackend backend, IReadOnlyList<MeshFileEntry> rows,
        CancellationToken token)
    {
        if (!ThugPs2ParkCatalog.IsArchiveCandidate(backend)) return;
        // Nested PRE entries can have the same relative names. Only the owner of the GEOM may supply its catalog.
        var rootRows = rows.Where(row => row.IsPs2Geom && row.Source is ArchiveAssetSource member &&
            ReferenceEquals(member.Backend, backend));
        Bind(rootRows, ThugPs2ParkCatalog.ReadArchive(backend, token), token);
    }

    internal static void ApplyFolder(List<MeshFileEntry> rows, IEnumerable<string> wadPaths,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var loose = rows.Where(row => row.IsPs2Geom && row.Source.FileSystemPath is not null)
            .ToLookup(LooseInstall, Paths);
        foreach (var group in loose)
        {
            token.ThrowIfCancellationRequested();
            if (group.Key is { } install)
                Bind(group, ThugPs2ParkCatalog.ReadLoose(install, token), token);
        }

        foreach (var wad in wadPaths)
        {
            token.ThrowIfCancellationRequested();
            var install = Path.GetDirectoryName(Path.GetFullPath(wad))!;
            var local = loose[install];
            var named = local.Where(row => row.ThugPs2Park is not null)
                .ToDictionary(row => row.ThugPs2Park!.LevelStem, Paths);
            ArchiveAssetBackend? backend;
            try
            {
                backend = owner.OpenFolderArchive(wad, token, ".wad", ArchiveAssetType.Wad);
            }
            catch (Exception error) when (named.Count > 0 && ThugPs2ParkCatalog.IsOptionalWadFailure(error))
            {
                continue;
            }
            if (backend is null) continue;
            var localByPath = local.ToLookup(row => Path.GetFullPath(row.FilePath), Paths);
            foreach (var park in ThugPs2ParkCatalog.ReadArchive(backend, token))
            {
                token.ThrowIfCancellationRequested();
                if (named.TryGetValue(park.LevelStem, out var existing))
                {
                    if (existing.ThugPs2Park is { Artwork: null } extracted && park.Artwork is not null)
                        existing.ThugPs2Park = extracted with { Artwork = park.Artwork };
                    continue;
                }
                if (park.Scene is not ArchiveAssetSource main) continue;
                var row = MeshConverterTabFileScanner.ScanPs2GeomFile(main, main.DisplayName, "");
                if (row is null) continue;
                row.ThugPs2Park = park;
                rows.Add(row);
                MarkLooseCounterpart(main);
                MarkLooseCounterpart(park.Sky);
                MarkLooseCounterpart(park.OuterShell);
            }

            // Keep incomplete extracted GEOMs available individually when the archive supplies the whole park.
            void MarkLooseCounterpart(AssetSource? source)
            {
                if (source is not ArchiveAssetSource archived) return;
                var member = archived.Entry.FullName.Replace('\\', '/').TrimStart('/');
                var path = Path.GetFullPath(Path.Combine(install, "SKATE5", member));
                foreach (var raw in localByPath[path])
                    if (raw.ThugPs2Park is null) raw.IsThugPs2ParkComponent = true;
            }
        }
    }

    private static string? LooseInstall(MeshFileEntry row)
    {
        if (row.Source.FileSystemPath is not { } path) return null;
        var levels = new FileInfo(path).Directory?.Parent;
        if (levels?.Parent is not { } skate5 || !Paths.Equals(levels.Name, "Levels") ||
            !Paths.Equals(skate5.Name, "SKATE5") || Paths.Equals(skate5.Parent?.Name, "MTX")) return null;
        return skate5.Parent?.FullName;
    }

    private static void Bind(IEnumerable<MeshFileEntry> rows, IReadOnlyList<Park> parks, CancellationToken token)
    {
        if (parks.Count == 0) return;
        var bySource = rows.ToLookup(row => Key(row.Source), Paths);
        foreach (var park in parks)
        {
            token.ThrowIfCancellationRequested();
            foreach (var main in bySource[Key(park.Scene)])
            {
                main.ThugPs2Park = park;
                main.IsThugPs2ParkComponent = false;
            }
            MarkComponent(park.Sky);
            MarkComponent(park.OuterShell);
        }

        void MarkComponent(AssetSource? component)
        {
            if (component is null) return;
            foreach (var raw in bySource[Key(component)])
                if (raw.ThugPs2Park is null) raw.IsThugPs2ParkComponent = true;
        }
    }

    // Archive callers have already restricted the lookup to one backend; its catalog admits unique member paths.
    private static string Key(AssetSource source) => source is ArchiveAssetSource archived
        ? archived.Entry.FullName
        : Path.GetFullPath(source.FileSystemPath!);
}
