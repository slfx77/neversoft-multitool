// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Exact DATAP child paths owned by a selected loose or retained PS2 WorldZone.</summary>
internal sealed class Ps2WorldzoneInstall
{
    private readonly string? _dataDirectory;
    private readonly ArchiveAssetBackend? _wad;

    private Ps2WorldzoneInstall(string? dataDirectory, ArchiveAssetBackend? wad)
    {
        _dataDirectory = dataDirectory;
        _wad = wad;
    }

    internal static Ps2WorldzoneInstall? FromZone(AssetSource selected, CancellationToken token,
        string? requiredZone = null)
    {
        token.ThrowIfCancellationRequested();
        if (selected is FileSystemAssetSource file)
        {
            var path = Path.GetFullPath(file.FileSystemPath);
            var data = Directory.GetParent(path)?.Parent?.Parent?.Parent;
            if (data is null || !data.Name.Equals("DATAP", StringComparison.OrdinalIgnoreCase) ||
                (data.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            var zone = Path.GetRelativePath(data.FullName, path).Replace('\\', '/');
            return MatchesZone(zone, requiredZone) &&
                FileSystemAssetSource.FindRelativeFile(data.FullName, zone) is not null
                ? new Ps2WorldzoneInstall(data.FullName, null) : null;
        }
        if (selected is not ArchiveAssetSource member || member.Backend.Type != ArchiveAssetType.Wad ||
            member.Backend.FileSystem is not FileArchiveFileSystem ||
            !Path.GetFileName(member.Backend.ArchivePath).Equals("DATAP.WAD", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var memberPath = member.Entry.FullName.Replace('\\', '/');
        return MatchesZone(memberPath, requiredZone) && ReferenceEquals(member.Entry,
            FindWadEntry(member.Backend, memberPath, token)) ? new Ps2WorldzoneInstall(null, member.Backend) : null;
    }

    /// <summary>Opens the files of the game by their places below DATAP, from its folder or its archive.</summary>
    internal GameFiles OpenFiles() => _wad is { } wad ? new GameArchive(wad.FileSystem) : new GameFolder(_dataDirectory!);

    internal AssetSource? Find(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_wad is { } wad)
        {
            return FindWadEntry(wad, path, token) is { } entry ? new ArchiveAssetSource(wad, entry) : null;
        }
        return FileSystemAssetSource.FindRelativeFile(_dataDirectory!, path) is { } file
            ? new FileSystemAssetSource(file) : null;
    }

    private static bool MatchesZone(string path, string? required) =>
        (required is null || path.Equals(required, StringComparison.OrdinalIgnoreCase)) &&
        AssetSource.NormalizeRelativeCompanionPath(path)?.Split('/') is [var worlds, var zones, _, var file] &&
        worlds.Equals("worlds", StringComparison.OrdinalIgnoreCase) &&
        zones.Equals("worldzones", StringComparison.OrdinalIgnoreCase) &&
        file.EndsWith(".pak.ps2", StringComparison.OrdinalIgnoreCase);

    private static ArchiveEntry? FindWadEntry(ArchiveAssetBackend wad, string path, CancellationToken token)
    {
        ArchiveEntry? found = null;
        foreach (var entry in wad.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (found is not null || entry.IsCompressed || entry.Size <= 0)
            {
                return null;
            }
            found = entry;
        }
        return found;
    }
}
