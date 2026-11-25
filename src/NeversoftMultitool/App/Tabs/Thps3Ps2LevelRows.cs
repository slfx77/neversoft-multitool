// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Assets;
using Park = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkCatalog.Park;
using ParkAsset = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkCatalog.Asset;

namespace NeversoftMultitool;

/// <summary>Names the original THPS3 PS2 park occurrences without replacing their mesh sources.</summary>
internal static class Thps3Ps2LevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static bool IsCatalogCandidate(string name) =>
        Paths.Equals(name, "SKATE3.WAD") || Paths.Equals(name, "levels.qb") || Paths.Equals(name, "qb.pre");

    internal static void ApplyFolder(string directory, List<MeshFileEntry> rows, IEnumerable<string> candidates,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var inputs = candidates.ToArray();
        var binding = new Binding(rows, owner, directory, token);
        var catalogs = inputs.Select(Thps3Ps2ParkCatalog.FindLooseSource).OfType<string>()
            .Distinct(Paths).GroupBy(Thps3Ps2ParkPaths.DataForAsset, Paths)
            .Select(group => PreferredCatalog(group.Order(Paths).First(), directory)!);
        var selections = new Dictionary<string, Dictionary<string, MeshFileEntry>>(Paths);
        var complete = new HashSet<string>(Paths);
        foreach (var catalog in catalogs)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var parks = Thps3Ps2ParkCatalog.ReadLoose(catalog, out var authoredCount, token);
                var selected = new Dictionary<string, MeshFileEntry>(Paths);
                selections.Add(catalog, selected);
                binding.Apply(parks, selected);
                if (authoredCount > 0 && selected.Count == authoredCount &&
                    selected.Values.All(static row => row.Thps3Ps2LoadingArtwork is not null &&
                        row.Thps3Ps2Park?.HasTextureDictionaries == true))
                {
                    complete.Add(catalog);
                }
            }
            catch (Exception error) when (OptionalInputFailure(error))
            {
                // Independently parsed BSPs remain available when their optional menu cannot be read.
            }
        }

        foreach (var path in inputs.Where(path => Paths.Equals(Path.GetFileName(path), "SKATE3.WAD")))
        {
            token.ThrowIfCancellationRequested();
            var catalog = PreferredCatalog(Path.GetDirectoryName(path)!, directory);
            if (catalog is not null && complete.Contains(catalog))
            {
                continue;
            }
            try
            {
                var root = binding.OpenRoot(path);
                if (root is null)
                {
                    continue;
                }
                var selected = catalog is not null && selections.TryGetValue(catalog, out var existing)
                    ? existing : new Dictionary<string, MeshFileEntry>(Paths);
                binding.Apply(Thps3Ps2ParkCatalog.ReadArchive(root, token), selected);
            }
            catch (Exception error) when (OptionalInputFailure(error))
            {
                // A damaged optional WAD does not remove already parsed loose scenes.
            }
        }
    }

    internal static void ApplyArchive(ArchiveAssetBackend root, List<MeshFileEntry> rows,
        ExploreSourceLifetime owner,
        Dictionary<(ArchiveAssetBackend Parent, ArchiveEntry Entry), ArchiveAssetBackend?> children,
        CancellationToken token)
    {
        var parks = Thps3Ps2ParkCatalog.ReadArchive(root, token);
        if (parks.Count == 0)
        {
            return;
        }
        var binding = new Binding(rows, owner, null, token, root, children);
        binding.Apply(parks, new Dictionary<string, MeshFileEntry>(Paths));
    }

    private static bool OptionalInputFailure(Exception error) =>
        error is (IOException or InvalidDataException or UnauthorizedAccessException) &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);

    private static string? PreferredCatalog(string input, string selectedDirectory)
    {
        var catalog = Thps3Ps2ParkCatalog.FindLooseSource(input);
        if (catalog is null)
        {
            return null;
        }
        for (var directory = new FileInfo(catalog).Directory; directory is not null; directory = directory.Parent)
        {
            if (Paths.Equals(directory.Name, "SKATE3"))
            {
                var preferred = Thps3Ps2ParkCatalog.FindLooseSource(directory.FullName);
                return preferred is not null && WithinDirectory(selectedDirectory, preferred) ? preferred : catalog;
            }
        }
        return catalog;
    }

    private static bool WithinDirectory(string directory, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>One scan's borrowed roots and exact nested occurrences; the Explore owner alone retires them.</summary>
    private sealed class Binding
    {
        private readonly List<MeshFileEntry> _rows;
        private readonly ExploreSourceLifetime _owner;
        private readonly string? _directory;
        private readonly CancellationToken _token;
        private readonly Dictionary<string, ArchiveAssetBackend?> _roots = new(Paths);
        private readonly Dictionary<(ArchiveAssetBackend Parent, ArchiveEntry Entry), ArchiveAssetBackend?> _children;
        private readonly Dictionary<string, List<MeshFileEntry>> _physical = new(Paths);
        private readonly Dictionary<AssetReference, List<MeshFileEntry>> _archived = [];

        internal Binding(List<MeshFileEntry> rows, ExploreSourceLifetime owner, string? directory,
            CancellationToken token, ArchiveAssetBackend? root = null,
            Dictionary<(ArchiveAssetBackend Parent, ArchiveEntry Entry), ArchiveAssetBackend?>? children = null)
        {
            _rows = rows;
            _owner = owner;
            _directory = directory is null ? null : Path.GetFullPath(directory);
            _token = token;
            _children = children ?? [];
            if (root is not null)
            {
                _roots.Add(Path.GetFullPath(root.ArchivePath), root);
            }
            foreach (var row in rows.Where(static row => row.IsRwBsp))
            {
                token.ThrowIfCancellationRequested();
                Index(row.Source).Add(row);
            }
        }

        internal ArchiveAssetBackend? OpenRoot(string path)
        {
            _token.ThrowIfCancellationRequested();
            var full = Path.GetFullPath(path);
            if (_roots.TryGetValue(full, out var root))
            {
                return root;
            }
            if (!WithinFolder(full))
            {
                return null;
            }
            var extension = Path.GetExtension(full);
            root = Paths.Equals(extension, ".wad")
                ? _owner.OpenFolderArchive(full, _token, extension, ArchiveAssetType.Wad)
                : _owner.OpenFolderArchive(full, _token, extension, ArchiveAssetType.Pre, ArchiveAssetType.CompressedPre);
            _roots.Add(full, root);
            return root;
        }

        internal void Apply(IReadOnlyList<Park> parks, Dictionary<string, MeshFileEntry> selected)
        {
            foreach (var candidate in parks)
            {
                _token.ThrowIfCancellationRequested();
                var source = ResolvePark(candidate, out var park);
                if (source is null)
                {
                    continue;
                }
                var mains = Index(source);
                selected.TryGetValue(park.LevelStem, out var main);
                if (main is null || main.Thps3Ps2Park?.HasTextureDictionaries == false && park.HasTextureDictionaries)
                {
                    var replacement = mains.FirstOrDefault();
                    if (replacement is null)
                    {
                        replacement = MeshConverterTabFileScanner.ScanRwBspFile(source, source.DisplayName, _directory ?? "");
                        _token.ThrowIfCancellationRequested();
                        if (replacement is null)
                        {
                            continue;
                        }
                        mains.Add(replacement);
                        _rows.Add(replacement);
                    }
                    if (main is not null && !ReferenceEquals(main, replacement))
                    {
                        replacement.Thps3Ps2LoadingArtwork ??= main.Thps3Ps2LoadingArtwork;
                        main.Thps3Ps2Park = null;
                        main.IsThps3Ps2ParkComponent = true;
                    }
                    main = replacement;
                    main.Thps3Ps2Park = park;
                    main.IsThps3Ps2ParkComponent = false;
                    selected[park.LevelStem] = main;
                }
                if (main.Thps3Ps2LoadingArtwork is null && park.Artwork is not null)
                {
                    main.Thps3Ps2LoadingArtwork = Resolve(park.Artwork);
                }
                foreach (var row in mains)
                {
                    if (!ReferenceEquals(row, main))
                    {
                        row.IsThps3Ps2ParkComponent = true;
                    }
                }
                MarkComponent(park.Main);
                MarkComponent(park.Sky);
                MarkComponent(park.AlternativeMain);
                MarkComponent(park.AlternativeSky);
                if (main.Thps3Ps2Park is { } accepted)
                {
                    MarkIdenticalDirectComponent(accepted.Main);
                    MarkIdenticalDirectComponent(accepted.Sky);
                }
                if (_directory is not null)
                {
                    MarkComponent(Thps3Ps2ParkCatalog.FindExpandedCounterpart(park.Main));
                    if (park.Sky is not null)
                    {
                        MarkComponent(Thps3Ps2ParkCatalog.FindExpandedCounterpart(park.Sky));
                    }
                }
            }
        }

        // An inaccessible primary pair can use a complete alternative pair, never a main from one and sky from another.
        private AssetSource? ResolvePark(Park candidate, out Park selected)
        {
            selected = candidate;
            if (ResolvePair(candidate.Main, candidate.Sky) is { } primary)
            {
                return primary;
            }
            if (candidate.AlternativeMain is not { } main ||
                (candidate.Sky is null) != (candidate.AlternativeSky is null))
            {
                return null;
            }
            selected = candidate with
            {
                Main = main,
                Sky = candidate.AlternativeSky,
                AlternativeMain = candidate.Main,
                AlternativeSky = candidate.Sky
            };
            return ResolvePair(selected.Main, selected.Sky);
        }

        private AssetSource? ResolvePair(ParkAsset main, ParkAsset? sky)
        {
            if (sky is not null && (main.MemberPath is null) != (sky.MemberPath is null))
            {
                return null;
            }
            var source = Resolve(main);
            return source is not null && (sky is null || Resolve(sky) is not null) ? source : null;
        }

        private void MarkComponent(ParkAsset? asset)
        {
            if (asset is null || Resolve(asset) is not { } source)
            {
                return;
            }
            foreach (var row in Index(source))
            {
                if (row.Thps3Ps2Park is null)
                {
                    row.IsThps3Ps2ParkComponent = true;
                }
            }
        }

        // Editor copies at the same authored path can differ; only byte-identical direct copies are components.
        private void MarkIdenticalDirectComponent(ParkAsset? asset)
        {
            if (asset is null)
            {
                return;
            }
            try
            {
                if (Thps3Ps2ParkCatalog.FindDirectCounterpart(asset) is not { } direct ||
                    Resolve(direct) is not { } copy || Index(copy) is not { Count: > 0 } rows ||
                    Resolve(asset) is not { } selected || !Thps3Ps2ParkContent.Matches(selected, copy, _token))
                {
                    return;
                }
                foreach (var row in rows)
                {
                    if (row.Thps3Ps2Park is null)
                    {
                        row.IsThps3Ps2ParkComponent = true;
                    }
                }
            }
            catch (Exception error) when (OptionalInputFailure(error))
            {
                // An unreadable optional duplicate remains independently visible.
            }
        }

        private AssetSource? Resolve(ParkAsset asset)
        {
            _token.ThrowIfCancellationRequested();
            if (asset.MemberPath is null)
            {
                return WithinFolder(asset.OwnerPath)
                    ? Thps3Ps2ParkCatalog.Resolve(asset, null, OpenNested, _token) : null;
            }
            return OpenRoot(asset.OwnerPath) is { } root
                ? Thps3Ps2ParkCatalog.Resolve(asset, root, OpenNested, _token) : null;
        }

        private ArchiveAssetBackend? OpenNested(ArchiveAssetBackend parent, ArchiveEntry entry, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var key = (parent, entry);
            if (!_children.TryGetValue(key, out var child))
            {
                child = _owner.OpenNested(parent, entry, token);
                _children.Add(key, child);
            }
            return child;
        }

        private bool WithinFolder(string path)
        {
            if (_directory is null)
            {
                return false;
            }
            return WithinDirectory(_directory, path);
        }

        private List<MeshFileEntry> Index(AssetSource source)
        {
            if (source is ArchiveAssetSource archived)
            {
                var key = _owner.GetReference(archived);
                if (!_archived.TryGetValue(key, out var rows))
                {
                    _archived.Add(key, rows = []);
                }
                return rows;
            }
            var path = Path.GetFullPath(source.FileSystemPath!);
            if (!_physical.TryGetValue(path, out var physical))
            {
                _physical.Add(path, physical = []);
            }
            return physical;
        }
    }
}
