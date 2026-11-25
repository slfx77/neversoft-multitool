// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Identifies a single THPS3 PS2 source generation without searching other game installations.</summary>
internal static class Thps3Ps2ParkPaths
{
    internal const string Manifest = "Scripts/levels.qb";
    internal const string PackedManifest = "pre/qb.pre";
    internal const string Disc = "SKATE3.WAD";
    internal static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static bool SameFile(string? a, string? b) => string.Equals(a, b,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static string? FindDisc(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var name = Path.GetFileName(path);
        string? root;
        if (Directory.Exists(path))
        {
            root = Same(name, "SKATE3") ? null : path;
        }
        else if (File.Exists(path) && (Same(name, Disc) || Same(name, "SKATE3.HED") || Same(name, "SLUS_200.13")))
        {
            root = Path.GetDirectoryName(path);
        }
        else
        {
            return null;
        }
        return root is not null && FileSystemAssetSource.FindRelativeFile(root, "SKATE3.HED") is not null
            ? FileSystemAssetSource.FindRelativeFile(root, Disc) : null;
    }

    internal static string? FindLooseSource(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (Directory.Exists(path))
        {
            var data = Same(Path.GetFileName(path), "SKATE3") ? path : DirectoryChild(path, "SKATE3");
            return data is null ? null : DefaultSource(data);
        }
        if (!File.Exists(path))
        {
            return null;
        }
        if (Same(Path.GetFileName(path), "SLUS_200.13"))
        {
            return FindLooseSource(Path.GetDirectoryName(path)!);
        }
        if (DataForAsset(path) is not { } owner)
        {
            return null;
        }
        if (Same(Path.GetFileName(path), "levels.qb") || Same(Path.GetFileName(path), "qb.pre"))
        {
            var relative = Path.GetRelativePath(owner, path);
            return FileSystemAssetSource.FindRelativeFile(owner, relative);
        }
        return DefaultSource(owner);
    }

    internal static string? DefaultSource(string root) => FileSystemAssetSource.FindRelativeFile(root, Manifest)
        ?? FileSystemAssetSource.FindRelativeFile(root, "pre/qb/scripts/levels.qb")
        ?? FileSystemAssetSource.FindRelativeFile(root, PackedManifest);

    internal static string? DataForAsset(string file)
    {
        var parent = new FileInfo(file).Directory;
        var name = Path.GetFileName(file);
        if (Same(name, "levels.qb") && parent is not null && Same(parent.Name, "scripts"))
        {
            var data = parent.Parent;
            if (Same(data?.Name, "qb") && Same(data?.Parent?.Name, "pre"))
            {
                data = data?.Parent?.Parent;
            }
            return Same(data?.Name, "SKATE3") ? data?.FullName : null;
        }
        if (Same(Path.GetExtension(name), ".bsp") && Same(parent?.Parent?.Name, "Levels"))
        {
            parent = parent?.Parent?.Parent?.Parent;
        }
        else if (!Same(Path.GetExtension(name), ".pre"))
        {
            return null;
        }
        return Same(parent?.Name, "pre") && Same(parent?.Parent?.Name, "SKATE3") ? parent?.Parent?.FullName : null;
    }

    internal static string? DirectoryChild(string parent, string name)
    {
        if (!Directory.Exists(parent))
        {
            return null;
        }
        var matches = Directory.EnumerateDirectories(parent).Where(path => Same(Path.GetFileName(path), name)).Take(2).ToArray();
        return matches.Length == 1 && (File.GetAttributes(matches[0]) & FileAttributes.ReparsePoint) == 0 ? matches[0] : null;
    }

    internal static bool IsDisc(ArchiveAssetBackend owner) => owner.FileSystem.Parent is null
        && owner.Type == ArchiveAssetType.Wad && Same(Path.GetFileName(owner.ArchivePath), Disc);
}
