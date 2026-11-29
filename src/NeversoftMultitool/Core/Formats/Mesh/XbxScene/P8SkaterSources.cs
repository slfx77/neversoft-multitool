// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves Project 8's original platform packages and model companions beneath one DATA directory.</summary>
internal static class P8SkaterSources
{
    private const string Ps3Profile = "qb.pak.ps3";
    private const string XboxProfile = "qb.pak.xen";
    private static readonly string[] ProfilePaths =
    [
        Ps3Profile, "PAK/" + Ps3Profile, "DATA/PAK/" + Ps3Profile, "USRDIR/DATA/PAK/" + Ps3Profile,
        "PS3_GAME/USRDIR/DATA/PAK/" + Ps3Profile, XboxProfile, "PAK/" + XboxProfile,
        "COMPRESSED/PAK/" + XboxProfile, "DATA/COMPRESSED/PAK/" + XboxProfile
    ];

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
            foreach (var relative in ProfilePaths)
            {
                if (FileSystemAssetSource.FindRelativeFile(path, relative) is { } candidate
                    && OwnedProfile(candidate) is { } profile)
                {
                    return profile;
                }
            }
            return null;
        }
        return OwnedProfile(path);
    }

    internal static bool IsXbox360(string profilePackage) =>
        Path.GetFileName(profilePackage).Equals(XboxProfile, StringComparison.OrdinalIgnoreCase);

    internal static string? DataDirectory(string profilePackage)
    {
        var pak = new FileInfo(profilePackage).Directory;
        if (pak is null || !pak.Name.Equals("PAK", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var data = pak.Parent;
        if (IsXbox360(profilePackage))
        {
            if (data is null || !data.Name.Equals("COMPRESSED", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            data = data.Parent;
        }
        else if (!Path.GetFileName(profilePackage).Equals(Ps3Profile, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return data is not null && data.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase) ? data.FullName : null;
    }

    private static string? OwnedProfile(string path)
    {
        if (DataDirectory(path) is not { } data)
        {
            return null;
        }
        var relative = IsXbox360(path) ? "COMPRESSED/PAK/" + XboxProfile : "PAK/" + Ps3Profile;
        return FileSystemAssetSource.FindRelativeFile(data, relative);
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

    internal static Thps3ProQb? Script(IArchiveFileSystem? pak, uint name, uint fullName, CancellationToken token,
        bool sectionedWideStrings = false)
    {
        var entry = Member(pak, ScriptType, name, fullName, token);
        if (entry is null)
        {
            return null;
        }
        using var stream = pak!.OpenRead(entry, token);
        return new Thps3ProQb(QbFile.Parse(stream, entry.Name, token, QbDialect.Standard, sectionedWideStrings), token);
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

    internal static FileSystemAssetSource? Skin(string data, string declared, bool isXbox360 = false)
    {
        if (!declared.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            || !declared.EndsWith(".skin", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var stem = declared[..^5];
        if (isXbox360)
        {
            return File(data, "COMPRESSED/" + stem + ".tex.xen") is not null
                ? File(data, "COMPRESSED/" + declared + ".xen") : null;
        }
        return File(data, stem + ".skiv.ps3") is not null && File(data, stem + ".tex.ps3") is not null
            && File(data, stem + ".tvx.ps3") is not null ? File(data, declared + ".ps3") : null;
    }
}
