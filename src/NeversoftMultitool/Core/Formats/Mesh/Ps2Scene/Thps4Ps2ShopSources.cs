// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Exact same-install loose, PRE and WAD inputs for a THPS4 PS2 shop recipe.</summary>
internal sealed class Thps4Ps2ShopSources
{
    internal const string ProfilePath = "scripts/skater_profile.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Func<string, CancellationToken, ArchiveAssetBackend?> _open;
    private readonly Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> _nested;
    private readonly Action<AssetSource>? _retainFile;
    private readonly Dictionary<string, ArchiveAssetBackend?> _packages = new(Names);
    private readonly Dictionary<string, AssetSource?> _files = new(Names);
    private readonly Dictionary<ArchiveAssetBackend, ExploreArchiveOccurrence> _occurrences = new(ReferenceEqualityComparer.Instance);
    private readonly ArchiveAssetBackend? _wad;
    private readonly ArchiveAssetBackend? _scripts;
    private readonly string _scriptPrefix;

    private Thps4Ps2ShopSources(string path, Func<string, CancellationToken, ArchiveAssetBackend?> open,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> nested,
        Action<AssetSource>? retainFile, ArchiveAssetBackend? selected, CancellationToken token)
    {
        PhysicalSource = path;
        _open = open;
        _nested = nested;
        _retainFile = retainFile;
        _scriptPrefix = "";
        if (Names.Equals(Path.GetFileName(path), "SKATE4.WAD"))
        {
            _wad = selected ?? open(path, token) ?? throw Missing(path);
            if (_wad.Type != ArchiveAssetType.Wad || !IsRoot(_wad, path))
            {
                throw Missing(path);
            }
            Register(_wad);
            DataDirectory = Path.Combine(Path.GetDirectoryName(path)!, "SKATE4");
        }
        else
        {
            DataDirectory = DataForSource(path) ?? throw Missing(path);
            if (Names.Equals(Path.GetFileName(path), "qb.pre"))
            {
                _scripts = selected ?? open(path, token) ?? throw Missing(path);
                if (!IsPre(_scripts) || !IsRoot(_scripts, path))
                {
                    throw Missing(path);
                }
                _packages.Add("qb", _scripts);
                Register(_scripts);
            }
            else if (!Names.Equals(Path.GetRelativePath(DataDirectory, path).Replace('\\', '/'), ProfilePath))
            {
                _scriptPrefix = "pre/qb/";
            }
        }
        Profile = Find(ProfilePath, "qb", token) ?? throw Missing(ProfilePath);
    }

    internal string PhysicalSource { get; }
    internal string DataDirectory { get; }
    internal AssetSource Profile { get; }

    internal static Thps4Ps2ShopSources Create(string path,
        Func<string, CancellationToken, ArchiveAssetBackend?> open,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> nested,
        Action<AssetSource>? retainFile = null, ArchiveAssetBackend? selected = null, CancellationToken token = default)
        => new(path, open, nested, retainFile, selected, token);

    /// <summary>Recognizes only the PS2 SKATE4 layout; an explicitly chosen script/package remains authoritative.</summary>
    internal static string? FindSourcePath(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (File.Exists(path))
        {
            var name = Path.GetFileName(path);
            if (Names.Equals(name, "SLUS_205.04"))
            {
                return FindSourcePath(Path.GetDirectoryName(path)!);
            }
            if (Names.Equals(name, "SKATE4.WAD") || Names.Equals(name, "SKATE4.HED"))
            {
                return Disc(Path.GetDirectoryName(path)!);
            }
            return DataForSource(path) is not null ? path : null;
        }
        if (!Directory.Exists(path))
        {
            return null;
        }
        if (Names.Equals(Path.GetFileName(path), "pre") && Directory.GetParent(path) is { } parent
            && Names.Equals(parent.Name, "SKATE4"))
        {
            return FindNonEmptyFile(path, "qb.pre");
        }
        var data = Names.Equals(Path.GetFileName(path), "SKATE4") ? path :
            FindDirectory(path, "SKATE4");
        if (data is not null)
        {
            var profile = FindNonEmptyFile(data, ProfilePath)
                ?? FindNonEmptyFile(data, "pre/qb/" + ProfilePath)
                ?? FindNonEmptyFile(data, "pre/qb.pre");
            if (profile is not null)
            {
                return profile;
            }
        }
        return Disc(path) ?? (Names.Equals(Path.GetFileName(path), "SKATE4")
            ? Disc(Path.GetDirectoryName(path)!) : null);
    }

    private static string? FindDirectory(string parent, string name)
    {
        var matches = Directory.EnumerateDirectories(parent).Where(path => Names.Equals(Path.GetFileName(path), name))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string? FindNonEmptyFile(string directory, string relative) =>
        FileSystemAssetSource.FindRelativeFile(directory, relative) is { } path && new FileInfo(path).Length > 0
            ? path : null;

    private static string? Disc(string directory) =>
        FileSystemAssetSource.FindRelativeFile(directory, "SKATE4.HED") is null ? null :
            FileSystemAssetSource.FindRelativeFile(directory, "SKATE4.WAD");

    internal static string? FindDisc(string input)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (!Directory.Exists(path))
        {
            return null;
        }
        return Disc(path) ?? (Names.Equals(Path.GetFileName(path), "SKATE4") ? Disc(Path.GetDirectoryName(path)!) : null);
    }

    private static string? DataForSource(string path)
    {
        var parent = new FileInfo(path).Directory;
        if (Names.Equals(Path.GetFileName(path), "qb.pre") && parent is { Parent: { } data }
            && Names.Equals(parent.Name, "pre") && Names.Equals(data.Name, "SKATE4"))
        {
            return data.FullName;
        }
        if (!Names.Equals(Path.GetFileName(path), "skater_profile.qb") || parent?.Parent is not { } root
            || !Names.Equals(parent.Name, "scripts"))
        {
            return null;
        }
        if (Names.Equals(root.Name, "SKATE4"))
        {
            return root.FullName;
        }
        return Names.Equals(root.Name, "qb") && root.Parent is { Parent: { } install } pre
            && Names.Equals(pre.Name, "pre") && Names.Equals(install.Name, "SKATE4") ? install.FullName : null;
    }

    /// <summary>Resolves one complete path and its original package; never searches arbitrary basename matches.</summary>
    internal AssetSource? Find(string relative, string package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (AssetSource.NormalizeRelativeCompanionPath(relative) is not { } member)
        {
            throw Missing(relative);
        }
        if (_files.TryGetValue(member, out var cached))
        {
            return cached;
        }
        AssetSource? source;
        if (_scripts is not null && member.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
        {
            source = FromArchive(_scripts, member, token);
        }
        else if (_wad is not null)
        {
            source = FromArchive(_wad, member, token) ?? FromPackage(package, member, token);
        }
        else if (member.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
        {
            source = FromFile(_scriptPrefix + member);
        }
        else
        {
            source = FromFile(member) ?? FromFile("pre/" + package + "/" + member);
            source ??= FromPackage(package, member, token);
        }
        _files.Add(member, source);
        return source;
    }

    private FileSystemAssetSource? FromFile(string relative)
    {
        if (FindNonEmptyFile(DataDirectory, relative) is not { } path)
        {
            return null;
        }
        var source = new FileSystemAssetSource(path);
        _retainFile?.Invoke(source);
        return source;
    }

    private ArchiveAssetSource? FromPackage(string name, string member, CancellationToken token)
    {
        if (!_packages.TryGetValue(name, out var package))
        {
            var relative = "pre/" + name + ".pre";
            if (_wad is not null && Unique(_wad, relative, token) is { IsCompressed: false } entry)
            {
                package = _nested(_wad, entry, token);
                if (package is not null)
                {
                    if (!ReferenceEquals(package.FileSystem.Parent, _wad.FileSystem)
                        || !Names.Equals(package.DisplayPath, _wad.DisplayPath + "::" + entry.FullName))
                    {
                        throw Missing(relative);
                    }
                    var parent = _occurrences[_wad];
                    _occurrences.Add(package, new ExploreArchiveOccurrence(new ExploreArchiveEntryIndex(
                        parent.Index.SourceId, package.Entries), parent, parent.Index.GetOrdinal(entry)));
                }
            }
            else if (_wad is null && FileSystemAssetSource.FindRelativeFile(DataDirectory, relative) is { } path)
            {
                package = _open(path, token);
                if (package is not null)
                {
                    if (!IsRoot(package, path))
                    {
                        throw Missing(relative);
                    }
                    Register(package);
                }
            }
            if (package is not null && !IsPre(package))
            {
                throw Missing(relative);
            }
            _packages.Add(name, package);
        }
        return package is null ? null : FromArchive(package, member, token);
    }

    private static ArchiveAssetSource? FromArchive(ArchiveAssetBackend backend, string path, CancellationToken token) =>
        Unique(backend, path, token) is { Size: > 0 } entry && (backend.Type != ArchiveAssetType.Wad || !entry.IsCompressed)
            ? new ArchiveAssetSource(backend, entry) : null;

    private static ArchiveEntry? Unique(ArchiveAssetBackend backend, string path, CancellationToken token)
    {
        ArchiveEntry? result = null;
        foreach (var entry in backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!Names.Equals(entry.FullName.Replace('\\', '/').TrimStart('/'), path))
            {
                continue;
            }
            if (result is not null)
            {
                throw new InvalidDataException($"Ambiguous THPS4 PS2 member '{path}'.");
            }
            result = entry;
        }
        return result;
    }

    private void Register(ArchiveAssetBackend backend) => _occurrences.TryAdd(backend,
        new ExploreArchiveOccurrence(new ExploreArchiveEntryIndex(new Uri(Path.GetFullPath(backend.ArchivePath)).AbsoluteUri,
            backend.Entries)));

    internal AssetReference GetReference(ArchiveAssetSource source) => _occurrences[source.Backend].GetReference(source.Entry);
    private static bool IsRoot(ArchiveAssetBackend source, string path) => source.FileSystem.Parent is null
        && Names.Equals(Path.GetFullPath(source.ArchivePath), Path.GetFullPath(path));
    private static bool IsPre(ArchiveAssetBackend source) => source.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre;
    private static InvalidDataException Missing(string path) => new($"Missing or unsupported THPS4 PS2 shop source '{path}'.");
}
