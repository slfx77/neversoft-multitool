// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Named Underground PS2 scenes in authored definition order, from one loose installation or root WAD.</summary>
internal static class ThugPs2ParkCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Park(string Name, string LevelStem, bool IsNetworkVariant, AssetSource Scene,
        AssetSource? Sky, AssetSource? OuterShell, AssetSource? Artwork);

    /// <summary>Accepts the install folder, SKATE5, or the exact scripts/game/Levels.qb under it.</summary>
    internal static string? FindLooseManifest(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var isFile = File.Exists(path);
        string? install;
        if (isFile)
        {
            if (!Names.Equals(Path.GetFileName(path), "Levels.qb")) return null;
            install = Directory.GetParent(path)?.Parent?.Parent?.Parent?.FullName;
        }
        else if (Directory.Exists(path))
        {
            install = Names.Equals(Path.GetFileName(path), "SKATE5") ? Directory.GetParent(path)?.FullName : path;
        }
        else return null;

        if (install is null || Names.Equals(Path.GetFileName(install), "MTX")) return null;
        var manifest = FileSystemAssetSource.FindRelativeFile(install, "SKATE5/" + ThugPs2LevelManifest.ManifestArchivePath);
        return isFile && !Names.Equals(manifest, path) ? null : manifest;
    }

    internal static bool IsArchiveCandidate(ArchiveAssetBackend backend) =>
        backend.Type == ArchiveAssetType.Wad && backend.FileSystem.NestingDepth == 0
        && Names.Equals(Path.GetFileName(backend.ArchivePath), "SKATE5.WAD")
        && !Names.Equals(Directory.GetParent(backend.ArchivePath)?.Name, "MTX");

    /// <summary>Ordinary sibling WAD read failures leave independently available loose parks usable.</summary>
    internal static bool IsOptionalWadFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);

    internal static IReadOnlyList<Park> ReadLoose(string installOrSkate5OrManifest, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var manifest = FindLooseManifest(installOrSkate5OrManifest);
            if (manifest is null) return [];
            var skate5 = Directory.GetParent(manifest)!.Parent!.Parent!.FullName;
            AssetSource? Find(string relative)
            {
                var path = FileSystemAssetSource.FindRelativeFile(skate5, relative);
                return path != null && new FileInfo(path).Length > 0 ? new FileSystemAssetSource(path) : null;
            }
            return Read(new FileSystemAssetSource(manifest), Find, token);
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
            if (!IsArchiveCandidate(backend)) return [];
            var paths = new Dictionary<string, ArchiveEntry?>(Names);
            foreach (var entry in backend.Entries)
            {
                token.ThrowIfCancellationRequested();
                var path = entry.FullName.Replace('\\', '/').Trim('/');
                if (!Names.Equals(path, ThugPs2LevelManifest.ManifestArchivePath)
                    && !path.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase)
                    && !path.EndsWith(".img.ps2", StringComparison.OrdinalIgnoreCase)) continue;
                if (!paths.TryAdd(path, entry)) paths[path] = null;
            }
            AssetSource? Find(string path) =>
                paths.GetValueOrDefault(path) is { IsCompressed: false, Size: > 0 } entry
                    ? new ArchiveAssetSource(backend, entry) : null;
            return Find(ThugPs2LevelManifest.ManifestArchivePath) is { } manifest ? Read(manifest, Find, token) : [];
        }
        catch (Exception ex) when (IsSourceFailure(ex)) { return []; }
    }

    private static IReadOnlyList<Park> Read(AssetSource manifest, Func<string, AssetSource?> find, CancellationToken token)
    {
        if (!ThugPs2LevelManifest.TryReadShippingEntries(manifest, out var entries, token)) return [];
        var result = new List<Park>();
        foreach (var group in entries.GroupBy(entry => entry.LevelName, Names))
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
            AddVariant(true);
            void AddVariant(bool network)
            {
                if (find(ThugPs2LevelManifest.ArchiveScenePath(entry.LevelName, network)) is not { } scene) return;
                result.Add(new Park(name, network ? entry.LevelName + "_net" : entry.LevelName, network, scene, sky, shell, art));
            }
        }
        return result;
    }

    private static bool IsSourceFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or OverflowException or KeyNotFoundException or IndexOutOfRangeException &&
        ArchiveFileSystem.IsUnmarkedInputFailure(ex);
}
