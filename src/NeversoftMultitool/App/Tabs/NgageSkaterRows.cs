// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

internal static class NgageSkaterRows
{
    internal static IEnumerable<MeshFileEntry> ReadFolder(string archivePath, string folder,
        ExploreSourceLifetime owner, CancellationToken token) =>
        owner.OpenFolderArchive(archivePath, token, ".dz", ArchiveAssetType.Dtrz) is { } archive
            ? ReadArchive(archive, folder, token) : [];

    internal static IEnumerable<MeshFileEntry> ReadArchive(ArchiveAssetBackend archive, string folder,
        CancellationToken token)
    {
        foreach (var actor in NgageSkaterCatalog.ReadArchive(archive, token))
        {
            if (Create(actor, folder, token) is { } row)
            {
                yield return row;
            }
        }
    }

    internal static MeshFileEntry? Create(NgageSkaterCatalog.Entry actor, string folder, CancellationToken token)
    {
        if (NgageSkaterCatalog.ReadSelectClip(actor, token) is null)
        {
            return null;
        }
        return MeshConverterTabFileScanner.ScanPsxFile(actor.Source, actor.Source.DisplayName, folder,
            browserName: actor.Name);
    }

    internal static (MeshFileEntry Row, MediaInputOwner Inputs) OpenForCapture(string path, string id,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var archive = ArchiveAssetBackend.TryOpen(path)
            ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
        var inputs = new MediaInputOwner(new ExploreArchiveOwner(archive.FileSystem));
        try
        {
            var actor = NgageSkaterCatalog.ReadArchive(archive, token)
                .FirstOrDefault(candidate => candidate.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            var row = Create(actor, "", token)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.MissingModel", actor.Source.EntryName));
            return (row, inputs);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [inputs], nameof(NgageSkaterRows));
            throw;
        }
    }
}
