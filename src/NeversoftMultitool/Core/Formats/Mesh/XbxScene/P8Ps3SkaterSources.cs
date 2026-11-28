// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Accesses the original PS3 packages and loose model quartets beneath one DATA directory.</summary>
internal static class P8Ps3SkaterSources
{
    internal const string ProfilePackage = "qb.pak.ps3";
    internal const uint ScriptType = 0xA7F505C4;
    internal const uint SkeletonType = 0x7330095C;
    internal const uint AnimationType = 0x745DCD45;

    internal static string? FindProfilePath(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (Directory.Exists(path))
        {
            foreach (var prefix in new[] { "", "PAK/", "DATA/PAK/", "USRDIR/DATA/PAK/", "PS3_GAME/USRDIR/DATA/PAK/" })
            {
                if (FileSystemAssetSource.FindRelativeFile(path, prefix + ProfilePackage) is { } candidate
                    && DataDirectory(candidate) is not null)
                {
                    return candidate;
                }
            }
            return null;
        }
        if (!Path.GetFileName(path).Equals(ProfilePackage, StringComparison.OrdinalIgnoreCase)
            || DataDirectory(path) is null || Path.GetDirectoryName(path) is not { } parent)
        {
            return null;
        }
        return FileSystemAssetSource.FindRelativeFile(parent, ProfilePackage);
    }

    internal static string? DataDirectory(string profilePackage)
    {
        var pak = new FileInfo(profilePackage).Directory;
        return pak is not null && pak.Name.Equals("PAK", StringComparison.OrdinalIgnoreCase)
            && pak.Parent is { } data && data.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase)
            ? data.FullName : null;
    }

    internal static IArchiveFileSystem? Open(string data, string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return FileSystemAssetSource.FindRelativeFile(data, relative) is { } path ? ArchiveFileSystem.TryOpen(path) : null;
    }

    internal static ArchiveEntry? Member(IArchiveFileSystem? pak, uint type, uint name, uint fullName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (pak?.Type != ArchiveAssetType.Pak)
        {
            return null;
        }
        ArchiveEntry? found = null;
        foreach (var entry in pak.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakTypeHash != type || entry.Crc != name || entry.PakFullNameChecksum != fullName)
            {
                continue;
            }
            if (found is not null || entry.PakParentChecksum != 0 || entry.Size is <= 0 or > 2 * 1024 * 1024)
            {
                return null;
            }
            found = entry;
        }
        return found;
    }

    internal static Thps3ProQb? Script(IArchiveFileSystem? pak, uint name, uint fullName, CancellationToken token)
    {
        var entry = Member(pak, ScriptType, name, fullName, token);
        if (entry is null)
        {
            return null;
        }
        using var stream = pak!.OpenRead(entry, token);
        return new Thps3ProQb(QbFile.Parse(stream, entry.Name, token), token);
    }

    internal static AssetSource? Detached(IArchiveFileSystem? pak, uint type, uint name, CancellationToken token)
    {
        var entry = Member(pak, type, name, name, token);
        if (entry is null)
        {
            return null;
        }
        using var stream = pak!.OpenRead(entry, token);
        var bytes = new byte[checked((int)entry.Size)];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return new BufferedAssetSource($"{pak.DisplayPath}::{entry.FullName}", entry.Name, bytes);
    }

    internal static FileSystemAssetSource? File(string data, string relative)
        => FileSystemAssetSource.FindRelativeFile(data, relative) is { } path && new FileInfo(path).Length > 0
            ? new FileSystemAssetSource(path) : null;

    internal static FileSystemAssetSource? Skin(string data, string declared)
    {
        if (!declared.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            || !declared.EndsWith(".skin", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var stem = declared[..^5];
        return File(data, stem + ".skiv.ps3") is not null && File(data, stem + ".tex.ps3") is not null
            && File(data, stem + ".tvx.ps3") is not null ? File(data, declared + ".ps3") : null;
    }
}
