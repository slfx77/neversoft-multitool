// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Park = NeversoftMultitool.Core.Formats.Mesh.Psp.PspRemixParkCatalog.Park;

namespace NeversoftMultitool;

/// <summary>Projects PSP menu records onto their original scene occurrences before mesh decoding.</summary>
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

    /// <summary>Opens just the selected main or network scene from its original loose park.</summary>
    internal static List<MeshFileEntry> FromLooseFile(string file, CancellationToken token)
    {
        var path = Path.GetFullPath(file);
        if (FindLoose([path], token).TryGetValue(path, out var park) && park is not null)
        {
            return [Create(park.Main, park, Path.GetFileName(path))];
        }

        // An explicit selection can also open an authored developer worldzone such as Marseilles.
        if (!PspLevelCompositionManifest.IsProject8WorldzoneScenePath(path))
        {
            return [];
        }

        var source = new FileSystemAssetSource(path);
        return PspRemixParkCatalog.TryResolveScene(source, token) is not null &&
            MeshConverterTabFileScanner.ScanFile(source, token) is { } row ? [row] : [];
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
            .ToLookup(row => PspRemixParkPaths.DataForLevel(row.Source.FileSystemPath!)!, Paths);

    /// <summary>The PSP and PS2 discs share the DATAP.WAD spelling and the folder scan's single open owner.</summary>
    internal static bool AddFolderArchive(ArchiveAssetBackend backend, IEnumerable<MeshFileEntry> local,
        string folder, List<MeshFileEntry> rows, CancellationToken token)
    {
        var parks = PspRemixParkCatalog.ReadArchive(backend, includeNetworkComponents: true, token);
        if (parks.Count == 0)
        {
            return false;
        }
        var named = local.Where(row => row.PspRemixPark?.Game == parks[0].Game)
            .ToDictionary(row => row.PspRemixPark!.LevelStem, Paths);
        var archived = new List<Park>();
        foreach (var park in PspRemixParkCatalog.WithNetworkVariants(parks))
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
                archived.Add(park);
            }
        }
        rows.AddRange(CreateArchiveRows(backend, archived, folder, token).Values);
        return true;
    }

    internal static Dictionary<ArchiveEntry, MeshFileEntry> FromArchive(ArchiveAssetBackend backend, CancellationToken token)
    {
        var parks = PspRemixParkCatalog.ReadArchive(backend, includeNetworkComponents: true, token);
        return CreateArchiveRows(backend, PspRemixParkCatalog.WithNetworkVariants(parks), null, token);
    }

    private static Dictionary<ArchiveEntry, MeshFileEntry> CreateArchiveRows(ArchiveAssetBackend backend,
        IEnumerable<Park> selections, string? folder, CancellationToken token)
    {
        var rows = new Dictionary<ArchiveEntry, MeshFileEntry>();
        foreach (var (entry, park) in PspRemixParkCatalog.MapArchiveRows(backend, selections, token))
        {
            token.ThrowIfCancellationRequested();
            var source = park?.Main ?? new ArchiveAssetSource(backend, entry);
            var relative = folder is null ? entry.FullName : $"{Path.GetRelativePath(folder, backend.ArchivePath)}::{entry.FullName}";
            rows.Add(entry, Create(source, park, relative));
        }
        return rows;
    }

    private static Dictionary<string, Park?> FindLoose(IEnumerable<string> files, CancellationToken token)
    {
        var found = new Dictionary<string, Park?>(Paths);
        var groups = files.Where(path => path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
            .GroupBy(PspRemixParkPaths.DataForLevel, Paths);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Key is not { } data)
            {
                continue;
            }
            var scanned = group.Select(Path.GetFullPath).ToHashSet(Paths);
            var parks = PspRemixParkCatalog.ReadLoose(data, includeNetworkComponents: true, token);
            foreach (var park in PspRemixParkCatalog.WithNetworkVariants(parks))
            {
                token.ThrowIfCancellationRequested();
                if (park.Main.FileSystemPath is not { } main || !scanned.Contains(main))
                {
                    continue;
                }
                found[main] = park;
                AddComponent(park.Sky);
                AddComponent(park.OuterShell);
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
