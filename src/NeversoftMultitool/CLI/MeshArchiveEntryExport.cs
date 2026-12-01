// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class MeshArchiveEntryExport
{
    internal static int Execute(string path, string entry, string output, MeshOutputFormat format,
        string? blenderHelper, float scale, bool includeCollision, string? texturePath, string? skeletonPath,
        IStringCatalog catalog, CancellationToken token)
    {
        var ps3 = ProvingGroundPs3PropSource.IsPackage(path);
        if (!ps3 && !ProvingGroundXenPropSource.IsPackage(path))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.EntryPackageRequired");
            return 1;
        }
        if (texturePath is not null || skeletonPath is not null)
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.EntryExternalCompanions");
            return 1;
        }
        try
        {
            return NdsCartridgeInputs.Run(inputs =>
            {
                var archive = MeshRenderArchiveInput.Open(path, entry, catalog, token);
                inputs.Add(archive);
                var source = archive.Source;
                var name = FindName(source, ps3, token)
                    ?? throw new InvalidDataException(catalog.GetString("CLI.Mesh.EntryOwnerRequired"));

                var request = new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = MeshTypeDetector.GetStem(source.EntryName),
                    SourceKind = ModelSourceKind.XbxScene,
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
                    });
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
            return ProvingGroundXenPropSource.Resolve(source, token) is null ? null : ProvingGroundXenPropSource.Name;
        }
        using var prop = ProvingGroundPs3PropSource.TryOpen(source, token);
        return prop?.Name;
    }
}
