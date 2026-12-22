// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Exact child paths of the game's data folder, owned by a selected loose or retained WorldZone. A path is asked for by its
///     name in the PS2 version; the Windows version has the same files with the ending <c>.wpc</c>, in the folder <c>data</c>.
/// </summary>
internal sealed class Ps2WorldzoneInstall
{
    private const string Ps2Package = ".pak.ps2";
    private const string WindowsPackage = ".pak.wpc";

    private readonly string? _dataDirectory;
    private readonly ArchiveAssetBackend? _wad;

    private readonly bool _isWindows;

    private Ps2WorldzoneInstall(string? dataDirectory, ArchiveAssetBackend? wad, bool isWindows = false)
    {
        _isWindows = isWindows;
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
            var isWindows = path.EndsWith(WindowsPackage, StringComparison.OrdinalIgnoreCase);
            if (data is null || !data.Name.Equals(isWindows ? "data" : "DATAP", StringComparison.OrdinalIgnoreCase) ||
                (data.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            var zone = Path.GetRelativePath(data.FullName, path).Replace('\\', '/');
            return MatchesZone(isWindows ? zone[..^WindowsPackage.Length] + Ps2Package : zone, requiredZone) &&
                FileSystemAssetSource.FindRelativeFile(data.FullName, zone) is not null
                ? new Ps2WorldzoneInstall(data.FullName, null, isWindows) : null;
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
        if (_isWindows && path.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^".ps2".Length] + ".wpc";
        }
        return FileSystemAssetSource.FindRelativeFile(_dataDirectory!, path) is { } file
            ? new FileSystemAssetSource(file) : null;
    }

    private static bool MatchesZone(string path, string? required) =>
        (required is null || path.Equals(required, StringComparison.OrdinalIgnoreCase)) &&
        AssetSource.NormalizeRelativeCompanionPath(path)?.Split('/') is [var worlds, var zones, _, var file] &&
        worlds.Equals("worlds", StringComparison.OrdinalIgnoreCase) &&
        zones.Equals("worldzones", StringComparison.OrdinalIgnoreCase) &&
        file.EndsWith(Ps2Package, StringComparison.OrdinalIgnoreCase);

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
