// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves stock THAW Xbox 360 packages and detached named members below the selected install.</summary>
internal static class ThawXenSkaterSources
{
    internal const string ProfilePackage = "Compressed/Pak/qb.pak.xen";
    internal const string CasPackage = "Compressed/Pak/CAS/cas_xen.pak.xen";
    internal const string MenuPackage = "Compressed/Worlds/worldZones/z_mainmenu/z_mainmenu.pak.xen";
    internal const string GlobalPackage = "Compressed/Worlds/Global/global.pak.xen";

    internal static string? InstallRoot(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.GetFullPath(input);
        var folder = Directory.Exists(path) ? new DirectoryInfo(path) : null;
        if (folder is not null)
        {
            if ((folder.Name.Equals("data", StringComparison.OrdinalIgnoreCase)
                || folder.Name.Equals("Compressed", StringComparison.OrdinalIgnoreCase))
                && FileSystemAssetSource.FindRelativeFile(folder.FullName, "default.xex") is null)
            {
                folder = folder.Parent;
            }
        }
        else if (File.Exists(path))
        {
            var file = new FileInfo(path);
            if (file.Name.Equals("default.xex", StringComparison.OrdinalIgnoreCase))
            {
                folder = file.Directory;
            }
            else if (file.Name.Equals("qb.pak.xen", StringComparison.OrdinalIgnoreCase))
            {
                folder = file.Directory?.Parent?.Parent;
                if (folder is null || !string.Equals(FileSystemAssetSource.FindRelativeFile(folder.FullName, ProfilePackage),
                        path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return null;
                }
            }
        }
        return folder is not null && FileSystemAssetSource.FindRelativeFile(folder.FullName, "default.xex") != null
            ? folder.FullName : null;
    }

    internal static IArchiveFileSystem? Open(string root, string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = FileSystemAssetSource.FindRelativeFile(root, relative);
        return path is null ? null : ArchiveFileSystem.TryOpen(path);
    }

    internal static AssetSource? Read(IArchiveFileSystem? package, string relative, uint type, uint assetKey, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (package?.Type != ArchiveAssetType.Pak)
        {
            return null;
        }
        ArchiveEntry? match = null;
        foreach (var entry in package.Entries)
        {
            token.ThrowIfCancellationRequested();
            var samePath = entry.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase);
            if (!samePath && entry.PakAssetChecksum != assetKey)
            {
                continue;
            }
            if (!samePath || entry.PakAssetChecksum != assetKey || match != null ||
                entry.PakTypeHash != type || entry.Size is <= 0 or > 4 * 1024 * 1024)
            {
                return null;
            }
            match = entry;
        }
        if (match is null)
        {
            return null;
        }
        using var stream = package.OpenRead(match, token);
        var bytes = new byte[checked((int)match.Size)];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return new BufferedAssetSource($"{package.DisplayPath}::{match.FullName}", Path.GetFileName(relative), bytes);
    }

    internal static string? DataAsset(string root, string source, string sourceExtension, string extension)
    {
        if (!source.EndsWith(sourceExtension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var relative = source[..^sourceExtension.Length] + extension;
        var path = FileSystemAssetSource.FindRelativeFile(root, "data/" + relative);
        return path is not null && new FileInfo(path).Length > 0 ? path : null;
    }
}
