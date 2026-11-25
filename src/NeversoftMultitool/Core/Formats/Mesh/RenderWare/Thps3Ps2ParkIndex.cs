// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Asset = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkCatalog.Asset;
using Entry = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2LevelManifest.Entry;
using Paths = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkPaths;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Indexes the manifest's exact runtime BSP paths once per representation, including ambiguous occurrences.</summary>
internal sealed class Thps3Ps2ParkIndex(IReadOnlyList<Entry> entries)
{
    private static readonly string[] DictionaryExtensions = [".tex"];
    private static readonly string[] DictionarySubdirectories = ["TEX", "Textures"];
    private readonly HashSet<string> _wanted = entries.SelectMany(static entry => entry.SkyAssetPath is { } sky
        ? new[] { entry.LevelAssetPath, sky } : [entry.LevelAssetPath]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Asset?> _assets = new(StringComparer.OrdinalIgnoreCase);

    internal bool TryPair(Entry entry, out Asset? main, out Asset? sky)
    {
        _assets.TryGetValue(entry.LevelAssetPath, out main);
        sky = entry.SkyAssetPath is { } path ? _assets.GetValueOrDefault(path) : null;
        return main != null && (entry.SkyAssetPath is null || sky != null);
    }

    internal void ReadExpanded(string pre, CancellationToken token)
    {
        var tree = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var path in Directory.EnumerateFiles(pre, "*.bsp", tree))
        {
            token.ThrowIfCancellationRequested();
            var folder = new FileInfo(path).Directory;
            if (folder?.Parent is { } levels && Paths.Same(levels.Name, "Levels"))
            {
                var member = $"{levels.Name}/{folder.Name}/{Path.GetFileName(path)}";
                if (_wanted.Contains(member))
                {
                    var stem = Path.GetFileNameWithoutExtension(path);
                    var dictionary = new FileSystemAssetSource(path).TryResolveCompanionPath(stem, DictionaryExtensions, DictionarySubdirectories);
                    Add(member, new Asset(path, null, null) { HasTextureDictionary = dictionary is not null });
                }
            }
        }
    }

    internal void ReadPhysicalPackages(string pre, CancellationToken token)
    {
        var files = new DirectoryInfo(pre).EnumerateFiles()
            .Where(static file => Paths.Same(file.Extension, ".pre") && (file.Attributes & FileAttributes.ReparsePoint) == 0);
        foreach (var group in files.GroupBy(static file => file.Name, StringComparer.OrdinalIgnoreCase))
        {
            var ambiguous = group.Skip(1).Any();
            foreach (var package in group)
            {
                token.ThrowIfCancellationRequested();
                AddTable(Thps3Ps2LevelPackages.ReadTable(package.OpenRead), package.FullName, null, ambiguous, token);
            }
        }
    }

    internal void ReadDiscPackages(ArchiveAssetBackend wad, CancellationToken token)
    {
        var packages = new Dictionary<string, List<ArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in wad.Entries)
        {
            token.ThrowIfCancellationRequested();
            var package = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (!Thps3Ps2LevelPackages.IsPackagedPre(package))
            {
                continue;
            }
            if (!packages.TryGetValue(package, out var matches))
            {
                packages.Add(package, matches = []);
            }
            matches.Add(entry);
        }
        var owner = Path.GetFullPath(wad.ArchivePath);
        foreach (var (package, matches) in packages)
        {
            foreach (var entry in matches)
            {
                token.ThrowIfCancellationRequested();
                var table = Thps3Ps2LevelPackages.ReadTable(() => wad.FileSystem.OpenRead(entry, token));
                AddTable(table, owner, package, matches.Count != 1, token);
            }
        }
    }

    private void AddTable(IReadOnlyList<ArchiveEntry> entries, string owner, string? package, bool ambiguous, CancellationToken token)
    {
        var dictionaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var member = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (member.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) && !dictionaries.Add(member))
            {
                duplicates.Add(member);
            }
        }
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var member = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (_wanted.Contains(member))
            {
                var dictionary = member[..^4] + ".tex";
                Add(member, ambiguous ? null : new Asset(owner, package, member)
                {
                    HasTextureDictionary = dictionaries.Contains(dictionary) && !duplicates.Contains(dictionary)
                });
            }
        }
    }

    private void Add(string path, Asset? source)
    {
        if (!_assets.TryAdd(path, source))
        {
            _assets[path] = null;
        }
    }
}
