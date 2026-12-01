// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.N64;

namespace NeversoftMultitool;

/// <summary>Shows the original THPS2 profile and outfit ID on its carved model row.</summary>
internal static class N64SkaterRows
{
    internal static IEnumerable<MeshFileEntry> ReadCartridge(string path, string folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return IsSupported(path) && owner.OpenFolderArchive(path, token, ".z64", ArchiveAssetType.N64) is { } cartridge
            ? Read(cartridge, folder, token).Values : [];
    }

    internal static bool IsSupported(string path)
    {
        try
        {
            return Thps2N64SkaterCatalog.IsSupportedCartridge(path);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static Dictionary<ArchiveEntry, MeshFileEntry> Read(ArchiveAssetBackend cartridge, string? folder,
        CancellationToken token)
    {
        var rows = new Dictionary<ArchiveEntry, MeshFileEntry>();
        var relativeCartridge = folder is null ? null : Path.GetRelativePath(folder, cartridge.ArchivePath);
        foreach (var actor in Thps2N64SkaterCatalog.Read(cartridge, token))
        {
            token.ThrowIfCancellationRequested();
            var shell = actor.Source;
            var relative = relativeCartridge is null ? null : $"{relativeCartridge}::{shell.Entry.FullName}";
            var row = Create(actor, relative);
            if (row is not null)
            {
                rows.Add(shell.Entry, row);
            }
        }

        return rows;
    }

    internal static MeshFileEntry? Create(Thps2N64SkaterCatalog.Entry actor, string? relative = null) =>
        MeshConverterTabFileScanner.ScanN64ModelFile(actor.Source, actor.Source.DisplayName, rootDir: "",
            browserName: $"{actor.Name} ({actor.Id})", relativePath: relative, skaterId: actor.Id);
}
