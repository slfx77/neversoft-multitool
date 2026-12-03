// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports one original DS drawing model with an optional source-bound animation.</summary>
internal static class NdsMeshEntryExport
{
    internal static int Execute(string input, string? entryPath, int? animationIndex, string output,
        MeshOutputFormat format, string? blenderHelper, IStringCatalog catalog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!OrdinalFileName.HasExtension(input, ".nds") || string.IsNullOrWhiteSpace(entryPath))
            {
                throw new ArgumentException(catalog.GetString("CLI.Mesh.NdsAnimationInputRequired"));
            }
            if (animationIndex is { } selectedClip)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(selectedClip);
            }

            if (entryPath.Split("::", StringSplitOptions.None) is not [var gobPart, var modelPart])
            {
                throw new ArgumentException(catalog.GetString("CLI.Mesh.NdsAnimationEntryInvalid"));
            }
            var gobPath = AssetPath.Normalize(gobPart);
            var modelPath = AssetPath.Normalize(modelPart);
            if (!OrdinalFileName.HasExtension(gobPath, ".gob") ||
                !OrdinalFileName.HasSuffix(modelPath, ".geometry.bin"))
            {
                throw new ArgumentException(catalog.GetString("CLI.Mesh.NdsAnimationEntryInvalid"));
            }

            return NdsCartridgeInputs.Run(inputs =>
            {
                var cartridge = ArchiveAssetBackend.TryOpen(input);
                if (cartridge is not null)
                {
                    inputs.Add(new ExploreArchiveOwner(cartridge.FileSystem));
                }
                token.ThrowIfCancellationRequested();
                if (cartridge?.Type != ArchiveAssetType.Nds)
                {
                    throw new InvalidDataException(catalog.Format("CLI.Mesh.NdsAnimationInvalidCartridge", input));
                }
                var gobEntry = NdsCartridgeInputs.FindOccurrence(cartridge, gobPath, catalog, token);
                _ = NdsCartridgeInputs.FindOccurrence(cartridge,
                    GobArchive.GetIndexPath(gobPath).Replace('\\', '/'), catalog, token);
                if (cartridge.TryOpenNested(gobEntry, token) is not { } gob)
                {
                    throw new InvalidDataException(catalog.Format("CLI.Mesh.NdsAnimationInvalidGob", gobPath));
                }
                inputs.Add(new ExploreArchiveOwner(gob.FileSystem));

                var source = new ArchiveAssetSource(gob, NdsCartridgeInputs.FindOccurrence(gob, modelPath, catalog, token));
                var stem = MeshTypeDetector.GetStem(source.EntryName);
                var document = new MeshModelParser().Parse(new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = stem,
                    SourceKind = ModelSourceKind.NdsModel,
                    NdsAnimationIndices = animationIndex is { } clip ? [clip] : null,
                    CancellationToken = token
                });
                if (animationIndex is { } expectedClip && document.Animations.Count != 1)
                {
                    throw new InvalidDataException(catalog.Format("CLI.Mesh.NdsAnimationUnavailable", expectedClip));
                }

                IReadOnlyList<string?> protectedSources = [cartridge.ArchivePath];
                if (format is MeshOutputFormat.Glb or MeshOutputFormat.Both)
                {
                    TransactionalOutputFile.RejectSourceAliases(Path.Combine(output, stem + ".glb"), protectedSources, token);
                }
                if (format is MeshOutputFormat.Blend or MeshOutputFormat.Both)
                {
                    TransactionalOutputFile.RejectSourceAliases(Path.Combine(output, stem + ".blend"), protectedSources, token);
                }
                var result = MeshExportCliOptions.ExecuteWithInputRetirement(() => ModelExportOperations.Execute(
                    document,
                    new MeshExportRequest
                    {
                        OutputDirectory = output,
                        OutputStem = stem,
                        Format = format,
                        BlenderHelperPath = blenderHelper,
                        ProtectedSourcePaths = protectedSources,
                        CancellationToken = token
                    }, ReportPublication));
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
            token.ThrowIfCancellationRequested();
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(entryPath ?? input),
                Markup.Escape(failure.Message));
            return 1;
        }
    }

    private static void ReportPublication(MeshExportResult publication)
    {
        foreach (var path in publication.OutputPaths)
        {
            AnsiConsole.WriteLine(path);
        }
        foreach (var warning in publication.Warnings)
        {
            AnsiConsole.WriteLine(warning);
        }
    }
}
