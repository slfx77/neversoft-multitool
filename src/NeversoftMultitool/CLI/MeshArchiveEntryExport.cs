// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class MeshArchiveEntryExport
{
    internal static int Execute(string path, string entry, string output, MeshOutputFormat format,
        string? blenderHelper, float scale, bool includeCollision, string? texturePath, string? skeletonPath,
        IStringCatalog catalog, CancellationToken token)
    {
        try
        {
            var selectedEntry = MeshRenderArchiveInput.NormalizeEntryPath(entry, catalog);
            var navigation = QbNavigationMesh.IsCandidateFileName(selectedEntry);
            var ps3 = ProvingGroundPs3PropSource.IsPackage(path);
            var havok = HavokCollisionFile.IsName(selectedEntry) &&
                (path.EndsWith(".pak.ps3", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".pak.xen", StringComparison.OrdinalIgnoreCase));
            if (!navigation && !havok && !ps3 && !ProvingGroundXenPropSource.IsPackage(path))
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.EntryPackageRequired");
                return 1;
            }
            if (texturePath is not null || skeletonPath is not null)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.EntryExternalCompanions");
                return 1;
            }

            return NdsCartridgeInputs.Run(inputs =>
            {
                var archive = MeshRenderArchiveInput.Open(path, selectedEntry, catalog, token);
                inputs.Add(archive);
                var source = archive.Source;
                if (navigation && (source.Backend.Type != ArchiveAssetType.Pak ||
                    source.Entry.PakTypeHash != QbNavigationMesh.PakTypeHash))
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Mesh.EntryPackageRequired"));
                }
                var stem = MeshTypeDetector.GetStem(source.EntryName);
                var name = havok || navigation ? stem : FindName(source, ps3, token)
                    ?? throw new InvalidDataException(catalog.GetString("CLI.Mesh.EntryOwnerRequired"));

                var request = new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = stem,
                    SourceKind = (navigation, havok) switch
                    {
                        (true, _) => ModelSourceKind.Navigation,
                        (_, true) => ModelSourceKind.Collision,
                        _ => ModelSourceKind.XbxScene
                    },
                    WorldzoneScale = scale,
                    IncludeCollisionOverlay = includeCollision,
                    CancellationToken = token
                };
                var result = MeshExportCliOptions.ExportRequest(request, output, format, blenderHelper, token,
                    exportStem: name, onPublished: publication =>
                    {
                        foreach (var file in publication.OutputPaths)
                        {
                            AnsiConsole.WriteLine(file);
                        }
                        foreach (var warning in publication.Warnings)
                        {
                            AnsiConsole.WriteLine(warning);
                        }
                    }, protectedSourcePaths: PakArchive.GetProtectedSourcePaths(path));
                if (result.OutputPaths.Count == 0)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Mesh.NoOutput"));
                }
                return 0;
            });
        }
        catch (Exception failure) when (failure is not OperationCanceledException &&
                                        !MeshExportCliOptions.HasPendingRetirement(failure))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(entry), Markup.Escape(failure.Message));
            return 1;
        }
    }

    private static string? FindName(AssetSource source, bool ps3, CancellationToken token)
    {
        if (!ps3)
        {
            return ProvingGroundXenPropSource.Resolve(source, token)?.Name;
        }
        using var prop = ProvingGroundPs3PropSource.TryOpen(source, token);
        return prop?.Name;
    }
}
