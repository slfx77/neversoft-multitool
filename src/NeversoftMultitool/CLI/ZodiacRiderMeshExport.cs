// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Media.Models;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class ZodiacRiderMeshExport
{
    internal static int Execute(string input, int clipIndex, int outfitIndex, string output, MeshOutputFormat format,
        string? blenderHelper, IStringCatalog catalog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegative(clipIndex);
            ArgumentOutOfRangeException.ThrowIfNegative(outfitIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(outfitIndex, ZodiacRiderAppearance.OutfitCount);
            if (!Path.GetExtension(input).Equals(".dat", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(catalog.GetString("CLI.Mesh.ZodiacAnimationInputRequired"));
            }

            return NdsCartridgeInputs.Run(inputs =>
            {
                var archive = ArchiveAssetBackend.TryOpen(input);
                if (archive is not null)
                {
                    inputs.Add(new ExploreArchiveOwner(archive.FileSystem));
                }
                token.ThrowIfCancellationRequested();
                if (archive is null || ZodiacRiderNativeSource.Find(archive) is not { } rider)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Mesh.ZodiacAnimationInputRequired"));
                }

                var request = new GbaClipExportRequest(rider, rider.EntryName,
                    ZodiacRiderNativeSource.DocumentName(outfitIndex), clipIndex,
                    output, null, format, GltfExportIntent.Interchange, blenderHelper, archive.ArchivePath,
                    ModelSourceKind.ZodiacRider, outfitIndex);
                var result = MeshExportCliOptions.ExecuteWithInputRetirement(() => GbaClipExportOperations.Execute(
                    request, published =>
                    {
                        foreach (var path in published.OutputPaths)
                        {
                            AnsiConsole.WriteLine(path);
                        }
                    }, token));
                if (result.Export.OutputPaths.Count == 0)
                {
                    throw new InvalidDataException(result.SkipReason ?? catalog.GetString("CLI.Mesh.NoOutput"));
                }
                return 0;
            });
        }
        catch (Exception failure) when (failure is not OperationCanceledException &&
                                        !MeshExportCliOptions.HasPendingRetirement(failure))
        {
            token.ThrowIfCancellationRequested();
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(input), Markup.Escape(failure.Message));
            return 1;
        }
    }
}
