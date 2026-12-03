// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

/// <summary>Maps THAW PS2 park IDs to the existing direct or exact archive-member WorldZone capture.</summary>
internal static class ThawWorldzoneNamedInput
{
    private const string DataDirectoryName = "DATAP";
    private const string ArchiveName = "DATAP.WAD";
    private const string ChapterScript = "scripts/game/menu/chapter_info.qb.ps2";

    internal static MeshRenderOptions Resolve(MeshRenderOptions options, CancellationToken token)
    {
        if (options.EntryPath is not null || options.SkaterId is not null || options.LevelName is not { } selected ||
            GetZonePath(selected) is not { } relativePath)
        {
            return options;
        }

        token.ThrowIfCancellationRequested();
        var input = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Input));
        if (!Directory.Exists(input))
        {
            return ResolveArchive(options, input, relativePath, token);
        }

        var isDataDirectory = Path.GetFileName(input).Equals(DataDirectoryName, StringComparison.OrdinalIgnoreCase);
        var loosePath = FileSystemAssetSource.FindRelativeFile(input,
            isDataDirectory ? relativePath : $"{DataDirectoryName}/{relativePath}");
        if (loosePath is not null && IsWorldzone(new FileSystemAssetSource(loosePath), token))
        {
            return options with { Input = loosePath, LevelName = null };
        }

        return !isDataDirectory && FileSystemAssetSource.FindRelativeFile(input, ArchiveName) is { } wad
            ? ResolveArchive(options, wad, relativePath, token)
            : options;
    }

    private static MeshRenderOptions ResolveArchive(MeshRenderOptions options, string path, string relativePath,
        CancellationToken token)
    {
        if (!Path.GetFileName(path).Equals(ArchiveName, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return options;
        }

        using var archive = ArchiveFileSystem.TryOpen(path);
        if (archive is not FileArchiveFileSystem { Type: ArchiveAssetType.Wad } ||
            ArchiveAssetBackend.TryBorrowLegacy(archive) is not { } backend ||
            backend.FindByPath(relativePath) is not { } entry ||
            !IsWorldzone(new ArchiveAssetSource(backend, entry), token))
        {
            return options;
        }

        return options with { Input = path, EntryPath = relativePath, LevelName = null };
    }

    // The retail chapter script is a member of the owning qb.pak/qb.pab pair. The existing
    // reader validates that pair's script path and the selected PAK's WorldZone type table.
    private static bool IsWorldzone(AssetSource source, CancellationToken token) =>
        Ps2WorldzoneGameScripts.TryRead(source, ChapterScript, token) is not null;

    private static string? GetZonePath(string selected)
    {
        var id = selected.Trim();
        if (id.Equals("Santa Monica", StringComparison.OrdinalIgnoreCase))
        {
            id = "z_sm";
        }

        if (!id.StartsWith("z_", StringComparison.OrdinalIgnoreCase) || id.Length <= 2 ||
            !id.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            return null;
        }

        var zone = id.EndsWith("_net", StringComparison.OrdinalIgnoreCase) ? id[..^4] : id;
        return $"worlds/worldzones/{zone}/{id}.pak.ps2";
    }
}
