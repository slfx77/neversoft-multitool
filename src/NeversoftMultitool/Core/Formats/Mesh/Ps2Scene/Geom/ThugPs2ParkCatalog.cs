// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Named THPS4, Underground and Underground 2 PS2 scenes from their original loose data or root WAD.</summary>
internal static class ThugPs2ParkCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal sealed record Park(string Name, string LevelStem, bool IsNetworkVariant, AssetSource Scene,
        AssetSource? Sky, AssetSource? OuterShell, AssetSource? Artwork)
    {
        internal int MenuIndex { get; init; }
    }

    /// <summary>Accepts an install, its game data directory, or the game's exact levels manifest under it.</summary>
    internal static string? FindLooseManifest(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (File.Exists(path))
        {
            if (!Names.Equals(Path.GetFileName(path), "Levels.qb")) return null;
            var data = DataForManifest(path);
            if (data is null || !IsDataDirectory(data.FullName)) return null;
            var found = FindUnder(data.Parent?.FullName, data.Name);
            return Paths.Equals(found, path) ? found : null;
        }
        if (!Directory.Exists(path)) return null;
        if (IsDataDirectory(path))
            return FindUnder(Directory.GetParent(path)?.FullName, Path.GetFileName(path));
        return FindUnder(path, "SKATE5") ?? FindUnder(path, "DATAP") ?? FindUnder(path, "SKATE4");

        static string? FindUnder(string? install, string dataName) =>
            install is not null && IsDataDirectory(Path.Combine(install, dataName))
                ? FileSystemAssetSource.FindRelativeFile(install, dataName + "/" + ManifestMember(dataName))
                : null;
    }

    private static string ManifestMember(string dataName) => Names.Equals(dataName, "SKATE4")
        ? "scripts/levels.qb" : ThugPs2LevelManifest.ManifestArchivePath;

    private static DirectoryInfo? DataForManifest(string manifest)
    {
        var folder = Directory.GetParent(manifest);
        return Names.Equals(folder?.Name, "game") ? folder?.Parent?.Parent : folder?.Parent;
    }

    internal static bool IsDataDirectory(string path) =>
        Names.Equals(Path.GetFileName(path), "SKATE4") || Names.Equals(Path.GetFileName(path), "DATAP")
        || Names.Equals(Path.GetFileName(path), "SKATE5")
        && !Names.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "MTX");

    internal static bool IsDiscPath(string path) =>
        Names.Equals(Path.GetExtension(path), ".wad") && IsDataDirectory(Path.ChangeExtension(path, null));

    /// <summary>A directly selected WAD or the matching sibling of an install. Explicit data trees stay loose.</summary>
    internal static string? FindDisc(string input, string? looseManifest)
    {
        if (!Directory.Exists(input)) return IsDiscPath(input) ? input : null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (IsDataDirectory(path)) return null;
        if (looseManifest is not null)
        {
            var data = DataForManifest(looseManifest);
            if (data?.Parent is null || !Paths.Equals(data.Parent.FullName, path)) return null;
            return FileSystemAssetSource.FindRelativeFile(path, data.Name + ".WAD");
        }
        var first = Names.Equals(Path.GetFileName(path), "MTX") ? null :
            FileSystemAssetSource.FindRelativeFile(path, "SKATE5.WAD");
        return first ?? FileSystemAssetSource.FindRelativeFile(path, "DATAP.WAD")
            ?? FileSystemAssetSource.FindRelativeFile(path, "SKATE4.WAD");
    }

    internal static string? ArchiveDataDirectory(ArchiveAssetBackend backend)
    {
        if (backend.Type != ArchiveAssetType.Wad || backend.FileSystem.NestingDepth != 0 || !IsDiscPath(backend.ArchivePath))
            return null;
        return Path.GetFileNameWithoutExtension(backend.ArchivePath).ToUpperInvariant();
    }

    // The original Underground native loader accepts only its own disc.
    internal static bool IsArchiveCandidate(ArchiveAssetBackend backend) =>
        ArchiveDataDirectory(backend) == "SKATE5";

    /// <summary>Ordinary sibling WAD read failures leave independently available loose parks usable.</summary>
    internal static bool IsOptionalWadFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);

    internal static IReadOnlyList<Park> ReadLoose(string input, CancellationToken token = default) =>
        ReadLoose(input, out _, token);

    internal static IReadOnlyList<Park> ReadLoose(string input, out string? manifest, CancellationToken token)
    {
        manifest = null;
        token.ThrowIfCancellationRequested();
        try
        {
            manifest = FindLooseManifest(input);
            if (manifest is null) return [];
            var data = DataForManifest(manifest)!;
            AssetSource? Find(string relative)
            {
                var path = FileSystemAssetSource.FindRelativeFile(data.FullName, relative);
                return path != null && new FileInfo(path).Length > 0 ? new FileSystemAssetSource(path) : null;
            }
            return Read(new FileSystemAssetSource(manifest), data.Name, Find, token);
        }
        catch (Exception ex) when (IsSourceFailure(ex)) { return []; }
    }

    /// <summary>All returned sources borrow the supplied archive. Its owner retains it while a row is in use.</summary>
    internal static IReadOnlyList<Park> ReadArchive(ArchiveAssetBackend backend, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        token.ThrowIfCancellationRequested();
        try
        {
            if (ArchiveDataDirectory(backend) is not { } data) return [];
            var manifestPath = ManifestMember(data);
            var paths = new Dictionary<string, ArchiveEntry?>(Names);
            foreach (var entry in backend.Entries)
            {
                token.ThrowIfCancellationRequested();
                var path = entry.FullName.Replace('\\', '/').Trim('/');
                if (!Names.Equals(path, manifestPath)
                    && !(data == "DATAP" && Names.Equals(path, Thug2Ps2LevelManifest.MenuManifestArchivePath))
                    && !path.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase)
                    && !path.EndsWith(".img.ps2", StringComparison.OrdinalIgnoreCase)) continue;
                if (!paths.TryAdd(path, entry)) paths[path] = null;
            }
            AssetSource? Find(string path) =>
                paths.GetValueOrDefault(path) is { IsCompressed: false, Size: > 0 } entry
                    ? new ArchiveAssetSource(backend, entry) : null;
            return Find(manifestPath) is { } manifest ? Read(manifest, data, Find, token) : [];
        }
        catch (Exception ex) when (IsSourceFailure(ex)) { return []; }
    }

    private static IReadOnlyList<Park> Read(AssetSource manifest, string dataName, Func<string, AssetSource?> find,
        CancellationToken token)
    {
        var thps4 = Names.Equals(dataName, "SKATE4");
        var entries = ReadDefinitions(manifest, dataName, find, token);
        var result = new List<Park>();
        foreach (var (menuIndex, group) in entries.GroupBy(entry => entry.LevelName, Names).Index())
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 1) continue;
            var entry = group.First();
            if (entry.DisplayName is not { } name) continue;
            var sky = entry.SkyName is { } skyName ? find(ThugPs2LevelManifest.ArchiveScenePath(skyName, false)) : null;
            var shell = entry.OuterShellName is { } shellName ? find(ThugPs2LevelManifest.ArchiveScenePath(shellName, false)) : null;
            if ((entry.SkyName != null && sky is null) || (entry.OuterShellName != null && shell is null)) continue;

            var art = entry.LoadingScreen is { } image ? find($"images/{image}.img.ps2") : null;
            AddVariant(false);
            if (!thps4) AddVariant(true);
            void AddVariant(bool network)
            {
                if (find(ThugPs2LevelManifest.ArchiveScenePath(entry.LevelName, network)) is not { } scene) return;
                result.Add(new Park(name, network ? entry.LevelName + "_net" : entry.LevelName, network, scene, sky, shell, art)
                    { MenuIndex = menuIndex });
            }
        }
        return result;
    }

    private sealed record Definition(string LevelName, string? DisplayName, string? SkyName, string? OuterShellName,
        string? LoadingScreen);

    private static IEnumerable<Definition> ReadDefinitions(AssetSource manifest, string dataName,
        Func<string, AssetSource?> find, CancellationToken token)
    {
        if (Names.Equals(dataName, "SKATE4"))
        {
            using var stream = manifest.OpenRead(token);
            var qb = QbFile.Parse(stream, manifest.EntryName, token, QbDialect.Thps4);
            if (!Thps4PcLevelManifest.TryParse(qb, out var definitions)) return [];
            // The PS2 level loader requires a unique owner for both each level and each named structure.
            var owners = new HashSet<string>(Names);
            var parks = new List<Definition>(definitions.Count);
            foreach (var entry in definitions.Values)
            {
                token.ThrowIfCancellationRequested();
                if (!owners.Add(entry.StructureName)) return [];
                parks.Add(new(entry.LevelName, entry.DisplayName, entry.SkyName, entry.OuterShellName, entry.LoadingScreen));
            }
            return parks;
        }

        IReadOnlyList<ThugPs2LevelManifest.Entry> entries;
        if (Names.Equals(dataName, "DATAP"))
        {
            if (find(Thug2Ps2LevelManifest.MenuManifestArchivePath) is not { } menu
                || !Thug2Ps2LevelManifest.TryReadCatalogDefinitions(manifest, menu, out entries, token)) return [];
        }
        else if (!ThugPs2LevelManifest.TryReadShippingEntries(manifest, out entries, token)) return [];
        return entries.Select(entry => new Definition(entry.LevelName, entry.DisplayName, entry.SkyName,
            entry.OuterShellName, entry.LoadingScreen));
    }

    private static bool IsSourceFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or OverflowException or KeyNotFoundException or IndexOutOfRangeException &&
        ArchiveFileSystem.IsUnmarkedInputFailure(ex);
}
