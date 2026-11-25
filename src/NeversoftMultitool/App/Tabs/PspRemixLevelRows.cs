// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Park = NeversoftMultitool.Core.Formats.Mesh.Psp.PspRemixParkCatalog.Park;

namespace NeversoftMultitool;

/// <summary>Projects Remix menu records onto their original scene occurrences before mesh decoding.</summary>
internal static class PspRemixLevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    // The optional pre-scan dialog also probes whole PSP level files. Discover the menu only if
    // its bounded sample reaches one of these files, and keep unrelated raw files in the sample.
    internal static IEnumerable<string> InputsToProbe(IReadOnlyList<string> files, CancellationToken token)
    {
        Dictionary<string, Park?>? claimed = null;
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            if (!path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase) ||
                !(claimed ??= FindLoose(files, token)).ContainsKey(Path.GetFullPath(path)))
            {
                yield return path;
            }
        }
    }

    /// <summary>Claims only files in this folder scan. Unmatched scenes retain ordinary mesh admission.</summary>
    internal static List<MeshFileEntry> FromFolder(string folder, List<string> sceneFiles, CancellationToken token)
    {
        var rows = new List<MeshFileEntry>();
        var claimed = FindLoose(sceneFiles, token);
        foreach (var (path, park) in claimed)
        {
            token.ThrowIfCancellationRequested();
            var row = Create(park?.Main ?? new FileSystemAssetSource(path), park, Path.GetRelativePath(folder, path));
            rows.Add(row);
        }
        if (claimed.Count > 0)
        {
            sceneFiles.RemoveAll(path => claimed.ContainsKey(Path.GetFullPath(path)));
        }

        return rows;
    }

    internal static ILookup<string, MeshFileEntry> LooseByData(IEnumerable<MeshFileEntry> rows) =>
        rows.Where(row => row.PspRemixPark is not null && row.Source.FileSystemPath is not null)
            .ToLookup(row => DataForLevel(row.Source.FileSystemPath!)!, Paths);

    /// <summary>The PSP and PS2 discs share the DATAP.WAD spelling and the folder scan's single open owner.</summary>
    internal static bool AddFolderArchive(ArchiveAssetBackend backend, IEnumerable<MeshFileEntry> local,
        string folder, List<MeshFileEntry> rows, CancellationToken token)
    {
        var parks = PspRemixParkCatalog.ReadArchive(backend, includeNetworkComponents: true, token);
        if (parks.Count == 0)
        {
            return false;
        }
        var named = local.ToDictionary(row => row.PspRemixPark!.LevelStem, Paths);
        var archived = new Dictionary<ArchiveEntry, MeshFileEntry>();
        foreach (var park in parks)
        {
            token.ThrowIfCancellationRequested();
            if (named.TryGetValue(park.LevelStem, out var main))
            {
                if (main.PspRemixPark is { Artwork: null } extracted && park.Artwork is not null)
                {
                    main.PspRemixPark = extracted with { Artwork = park.Artwork };
                }
            }
            else
            {
                AddArchiveOccurrences(archived, park, backend, folder);
            }
        }
        rows.AddRange(archived.Values);
        return true;
    }

    internal static Dictionary<ArchiveEntry, MeshFileEntry> FromArchive(ArchiveAssetBackend backend, CancellationToken token)
    {
        var rows = new Dictionary<ArchiveEntry, MeshFileEntry>();
        foreach (var park in PspRemixParkCatalog.ReadArchive(backend, includeNetworkComponents: true, token))
        {
            token.ThrowIfCancellationRequested();
            AddArchiveOccurrences(rows, park, backend, null);
        }
        return rows;
    }

    private static void AddArchiveOccurrences(Dictionary<ArchiveEntry, MeshFileEntry> rows, Park park,
        ArchiveAssetBackend backend, string? folder)
    {
        if (park.Main is not ArchiveAssetSource main || !ReferenceEquals(main.Backend, backend))
        {
            return;
        }
        Add(main.Entry, park);
        foreach (var entry in park.MainOccurrences)
        {
            if (!ReferenceEquals(entry, main.Entry))
            {
                Add(entry, null);
            }
        }
        foreach (var entry in park.SkyOccurrences)
        {
            Add(entry, null);
        }
        foreach (var entry in park.OuterShellOccurrences)
        {
            Add(entry, null);
        }
        foreach (var entry in park.NetworkMainOccurrences)
        {
            Add(entry, null);
        }

        void Add(ArchiveEntry entry, Park? menuPark)
        {
            if (rows.ContainsKey(entry))
            {
                return;
            }
            var source = ReferenceEquals(entry, main.Entry) ? main : new ArchiveAssetSource(backend, entry);
            var relative = folder is null ? entry.FullName : $"{Path.GetRelativePath(folder, backend.ArchivePath)}::{entry.FullName}";
            rows.Add(entry, Create(source, menuPark, relative));
        }
    }

    private static string? DataForLevel(string path)
    {
        var levels = new FileInfo(path).Directory?.Parent;
        return levels?.Parent is { } data && Paths.Equals(levels.Name, "levels") && Paths.Equals(data.Name, "datap")
            ? data.FullName : null;
    }

    private static Dictionary<string, Park?> FindLoose(IEnumerable<string> files, CancellationToken token)
    {
        var found = new Dictionary<string, Park?>(Paths);
        var groups = files.Where(path => path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
            .GroupBy(DataForLevel, Paths);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Key is not { } data)
            {
                continue;
            }
            var scanned = group.Select(Path.GetFullPath).ToHashSet(Paths);
            foreach (var park in PspRemixParkCatalog.ReadLoose(data, includeNetworkComponents: true, token))
            {
                token.ThrowIfCancellationRequested();
                if (park.Main.FileSystemPath is not { } main || !scanned.Contains(main))
                {
                    continue;
                }
                found[main] = park;
                AddComponent(park.Sky);
                AddComponent(park.OuterShell);
                AddComponent(park.NetworkMain);
            }

            void AddComponent(AssetSource? source)
            {
                if (source?.FileSystemPath is { } path && scanned.Contains(path))
                {
                    found.TryAdd(path, null);
                }
            }
        }
        return found;
    }

    internal static MeshFileEntry Create(AssetSource source, Park? park, string relative) => new()
    {
        FileName = source.EntryName,
        FilePath = source.DisplayName,
        RelativePath = relative,
        Format = XbxSceneFormatPolicy.PspLevelFormat,
        Source = source,
        PspRemixPark = park,
        IsPspRemixParkComponent = park is null,
        HasSupportedLevelObjectCompanion = PspRemixLevelObjectsSource.IsCandidate(source),
        ObjectCount = 0,
        MeshCount = 0
    };
}
