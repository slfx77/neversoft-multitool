// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Projects complete PS2 shop appearances while the selected profile and its original packages remain owned.</summary>
internal static class Thps4Ps2SkaterRows
{
    internal static IReadOnlyList<MeshFileEntry>? ReadFolder(string input, string folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        return Read(() => Thps4Ps2ShopCatalog.ReadFolder(input, OpenArchive, owner.OpenNested, token), folder, owner, token);

        ArchiveAssetBackend? OpenArchive(string path, CancellationToken ct)
        {
            var relative = Path.GetRelativePath(folder, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal))
            {
                return null;
            }
            return Path.GetExtension(path).Equals(".wad", StringComparison.OrdinalIgnoreCase)
                ? owner.OpenFolderArchive(path, ct, ".wad", ArchiveAssetType.Wad)
                : owner.OpenFolderArchive(path, ct, ".pre", ArchiveAssetType.Pre, ArchiveAssetType.CompressedPre);
        }
    }

    internal static IReadOnlyList<MeshFileEntry>? ReadArchive(ArchiveAssetBackend archive, ExploreSourceLifetime owner,
        string? folder, Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> openNested,
        CancellationToken token) => Read(() => Thps4Ps2ShopCatalog.ReadArchive(archive, openNested, token), folder, owner, token);

    private static MeshFileEntry[]? Read(Func<Thps4Ps2ShopCatalog?> open, string? folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        Thps4Ps2ShopCatalog? catalog = null;
        try
        {
            catalog = open();
            if (catalog is null)
            {
                return null;
            }
            owner.RegisterResource(catalog);
        }
        catch (InvalidDataException error) when (catalog is null && error.Data.Count == 0)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
        catch (Exception error)
        {
            if (catalog is not null)
            {
                AssetInputRetirement.RetireFailedAdmission(error, [new ExploreArchiveOwner(catalog)], nameof(Thps4Ps2SkaterRows));
            }
            if (DdxCompanionTextureCache.GetRetirement(error) is { } pending)
            {
                owner.RetainFailedInput(pending);
            }
            throw;
        }
        var source = catalog.ProfileSource;
        var relative = source.DisplayName;
        if (source is ArchiveAssetSource archive)
        {
            var reference = owner.GetReference(archive);
            relative = folder is null ? reference.Path :
                Path.GetRelativePath(folder, new Uri(reference.SourceId).LocalPath) + "::" + reference.Path;
        }
        else if (folder is not null && source.FileSystemPath is { } file)
        {
            relative = Path.GetRelativePath(folder, file);
        }
        return catalog.Entries.Select(actor => Create(catalog, actor, relative)).ToArray();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The returned owner retains the catalog. Failed selection retires or retains the owner before rethrowing.")]
    internal static (MeshFileEntry Row, MediaInputOwner Inputs)? TrySelect(string path, string id, CancellationToken token)
    {
        var pending = Thps4Ps2ShopCatalog.TryOpen(path, token);
        if (pending is null)
        {
            return null;
        }
        MediaInputOwner? inputs = null;
        try
        {
            var catalog = pending;
            inputs = new MediaInputOwner(new ExploreArchiveOwner(catalog));
            pending = null;
            token.ThrowIfCancellationRequested();
            var actor = catalog.Find(id) ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            var row = Create(catalog, actor, catalog.ProfileSource.EntryName);
            if (row.Source is ArchiveAssetSource archive)
            {
                var reference = catalog.GetReference(archive);
                row.ScannedSkaterIdentity = $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}::skater/{actor.Id}";
            }
            return (row, inputs);
        }
        catch (Exception error) when (inputs is not null)
        {
            AssetInputRetirement.RetireFailedAdmission(error, [inputs], nameof(Thps4Ps2SkaterRows));
            throw;
        }
        finally
        {
            pending?.Dispose();
        }
    }

    private static MeshFileEntry Create(Thps4Ps2ShopCatalog catalog, Thps4Ps2ShopCatalog.Entry actor, string relative)
    {
        var suffix = "::skaters/" + actor.Id;
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = catalog.ProfileSource.DisplayName + suffix,
            RelativePath = relative + suffix,
            Format = "THPS4 PS2 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Source = catalog.ProfileSource,
            Thps4Ps2Skater = new(catalog, actor)
        };
    }
}
