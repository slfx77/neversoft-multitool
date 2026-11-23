// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class PspArchiveMeshExport
{
    /// <summary>
    ///     Converts only the archive-local skin/rig relationships explicitly
    ///     authored by a physical Remix .cut.psp or Project 8 .pak.psp. This is
    ///     separate from ordinary mesh/archive discovery: directory scans do
    ///     not implicitly enumerate these containers or choose nearby rigs.
    /// </summary>
    /// <returns>Zero when all authored pairs complete; one for rejected inputs or any failed pair.</returns>
    /// <remarks>Confirmed outputs are reported on later failure or cancellation. A pending writer retains the archive until retirement.</remarks>
    /// <exception cref="OperationCanceledException">The original cancellation exception propagates after reporting retained outputs.</exception>
    internal static int Execute(
        string input,
        string output,
        string? texturePath,
        string? skeletonPath,
        float coordinateScale,
        bool verbose,
        MeshOutputFormat format,
        string? blenderHelperPath,
        bool includeCollisionOverlay,
        MeshAnimationExportOptions animationOptions,
        CancellationToken cancellationToken,
        IStringCatalog catalog)
    {
        var isCut = Path.GetFileName(input).EndsWith(".cut.psp", StringComparison.OrdinalIgnoreCase);
        var suffix = isCut ? ".cut.psp" : ".pak.psp";
        var archiveKind = isCut ? "CUT" : "PAK";
        if (!isCut && (animationOptions.IncludeAllPspCutAnimations
                       || animationOptions.PspCutAnimationIndices is { Count: > 0 }))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.PspAnimationOwnerRequired");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(skeletonPath))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.PspExternalSkeletonRejected", suffix);
            return 1;
        }

        if (BitConverter.SingleToInt32Bits(coordinateScale)
            != BitConverter.SingleToInt32Bits(1f))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.PspScaleRejected", suffix);
            return 1;
        }

        ArchiveAssetBackend? backend = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            backend = isCut
                ? ArchiveAssetBackend.TryOpenIncludingCut(input)
                : ArchiveAssetBackend.TryOpen(input);
            if (backend == null
                || backend.Type != (isCut ? ArchiveAssetType.Cut : ArchiveAssetType.Pak)
                || backend.FileSystem.NestingDepth != 0)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.InvalidPspArchive", Markup.Escape(Path.GetFileName(input)), suffix);
                return 1;
            }

            PspCutSkinRigResolver.Map? cutMap = null;
            PspPakSkinRigResolver.Map? pakMap = null;
            var hasOwnership = isCut
                ? PspCutSkinRigResolver.TryRead(backend, out cutMap) && cutMap != null
                : PspPakSkinRigResolver.TryRead(backend, out pakMap) && pakMap != null;
            if (!hasOwnership)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.MissingPspOwnership", Markup.Escape(Path.GetFileName(input)), archiveKind);
                return 1;
            }

            var bindings = isCut
                ? cutMap!.Bindings.Select(static binding => new PspArchiveBinding(
                    binding.SkinNameChecksum, binding.SkinEntryName, binding.SkinOffset,
                    binding.SkinSize, binding.SkeletonEntryName)).ToArray()
                : pakMap!.Bindings.Select(static binding => new PspArchiveBinding(
                    binding.SkinNameChecksum, binding.SkinEntryName, binding.SkinOffset,
                    binding.SkinSize, binding.SkeletonEntryName)).ToArray();
            if (bindings.Length == 0)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.NoPspBindings", Markup.Escape(Path.GetFileName(input)));
                return 1;
            }

            var candidates = new List<PspArchiveCandidate>(bindings.Length);
            var failed = 0;
            foreach (var binding in bindings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var matchingEntries = backend.Entries.Where(entry =>
                        (isCut ? entry.Crc : entry.PakAssetChecksum) == binding.SkinNameChecksum
                        && entry.Offset == binding.SkinOffset
                        && entry.Size == binding.SkinSize
                        && string.Equals(
                            entry.Name,
                            binding.SkinEntryName,
                            StringComparison.OrdinalIgnoreCase))
                    .Take(2)
                    .ToArray();
                if (matchingEntries.Length != 1)
                {
                    failed++;
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.AmbiguousPspSkin", Markup.Escape(binding.SkinEntryName));
                    continue;
                }

                var skinEntry = matchingEntries[0];
                var source = new ArchiveAssetSource(backend, skinEntry);
                try
                {
                    if (!PspGeMeshFile.TryParse(source.ReadBytes(), out var mesh)
                        || mesh == null)
                    {
                        failed++;
                        CliHelp.WriteMarkup(catalog, "CLI.Mesh.InvalidPspSkin", Markup.Escape(skinEntry.Name));
                        continue;
                    }

                    Ps2Skeleton? skeleton = null;
                    if (isCut && PspCutSkinRigResolver.TryPrepare(
                            backend,
                            skinEntry,
                            mesh,
                            cutMap!,
                            out var cutPrepared))
                    {
                        skeleton = cutPrepared?.Skeleton;
                    }
                    else if (!isCut && PspPakSkinRigResolver.TryPrepare(
                                 backend,
                                 skinEntry,
                                 mesh,
                                 pakMap!,
                                 out var pakPrepared))
                    {
                        skeleton = pakPrepared?.Skeleton;
                    }

                    if (skeleton == null)
                    {
                        failed++;
                        CliHelp.WriteMarkup(catalog, "CLI.Mesh.IncompatiblePspSkeleton", Markup.Escape(skinEntry.Name));
                        continue;
                    }

                    candidates.Add(new PspArchiveCandidate(
                        source.DisplayName,
                        source,
                        MeshTypeDetector.GetStem(skinEntry.Name),
                        skeleton,
                        binding.SkeletonEntryName));
                }
                catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
                {
                    failed++;
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(skinEntry.Name), Markup.Escape(ex.Message));
                }
            }

            if (candidates.Count == 0)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.NoPspPairs", Markup.Escape(Path.GetFileName(input)));
                return 1;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(output);
            AnsiConsole.MarkupLine(
                CliHelp.Markup(catalog, "CLI.Mesh.FoundPspPairs", candidates.Count) +
                (failed > 0 ? CliHelp.Markup(catalog, "CLI.Mesh.InvalidPspSuffix", failed) : ""));

            var byFile = candidates.ToDictionary(
                static candidate => candidate.VirtualPath,
                StringComparer.OrdinalIgnoreCase);
            var plan = MeshOutputPathPlanner.Plan(
                [.. candidates.Select(static candidate => candidate.VirtualPath)],
                file => byFile[file].OutputStem,
                null);
            var relocated = plan.Count(static planned => planned.Subdirectory.Length > 0);
            if (relocated > 0)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.RelocatedPspEntries", relocated);
            }

            var converted = 0;
            var totalTriangles = 0;
            foreach (var (file, subdirectory, exportStem) in plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = byFile[file];
                var publishedPaths = new List<string>();
                try
                {
                    var request = new MeshImportRequest
                    {
                        CancellationToken = cancellationToken,
                        Source = candidate.Source,
                        FileName = candidate.Source.EntryName,
                        OutputStem = candidate.OutputStem,
                        SourceKind = ModelSourceKind.XbxScene,
                        TexturePath = texturePath,
                        WorldzoneScale = coordinateScale,
                        IncludeCollisionOverlay = includeCollisionOverlay,
                        PreparedSkeleton = candidate.Skeleton,
                        PreparedSkeletonSourceName = candidate.SkeletonEntryName,
                        IncludeAllPspCutAnimations = animationOptions.IncludeAllPspCutAnimations,
                        PspCutAnimationIndices = animationOptions.PspCutAnimationIndices
                    };
                    var result = MeshExportCliOptions.ExportRequest(
                        request,
                        subdirectory.Length == 0
                            ? output
                            : Path.Combine(output, subdirectory),
                        format,
                        blenderHelperPath,
                        cancellationToken,
                        exportStem,
                        onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));

                    if (result.OutputPaths.Count == 0)
                    {
                        throw new InvalidDataException(catalog.GetString("CLI.Mesh.NoOutput"));
                    }

                    converted++;
                    totalTriangles += result.Triangles;
                    if (verbose)
                    {
                        var paths = string.Join(", ", result.OutputPaths.Select(Path.GetFileName));
                        CliHelp.WriteMarkup(catalog, "CLI.Mesh.ConvertedPspFile", Markup.Escape(candidate.Source.EntryName),
                            archiveKind, result.Triangles, Markup.Escape(paths));
                    }
                }
                catch (OperationCanceledException)
                {
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths, catalog);
                    throw;
                }
                catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
                {
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths, catalog);
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
                {
                    failed++;
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(candidate.Source.EntryName),
                        Markup.Escape(ex.Message));
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths, catalog);
                }
            }

            AnsiConsole.MarkupLine(
                CliHelp.Markup(catalog, "CLI.Mesh.PspSummary", converted, bindings.Length, totalTriangles) +
                (failed > 0 ? CliHelp.Markup(catalog, "CLI.Mesh.FailedSuffix", failed) : ""));
            return failed > 0 ? 1 : 0;
        }
        catch (Exception failure) when (MeshExportCliOptions.HasPendingRetirement(failure))
        {
            if (backend is not null)
            {
                MeshExportCliOptions.RetainSourceBehindPending(failure, backend.FileSystem);
                backend = null;
            }
            throw;
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or ArgumentException
                                       or OverflowException
                                       or ObjectDisposedException
                                       or NotSupportedException)
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.ArchiveReadError", Markup.Escape(Path.GetFileName(input)),
                Markup.Escape(ex.Message));
            return 1;
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    internal static bool IsPhysicalArchive(string input)
    {
        return File.Exists(input)
               && (Path.GetFileName(input).EndsWith(".cut.psp", StringComparison.OrdinalIgnoreCase)
                   || Path.GetFileName(input).EndsWith(".pak.psp", StringComparison.OrdinalIgnoreCase));
    }

    private readonly record struct PspArchiveBinding(
        uint SkinNameChecksum,
        string SkinEntryName,
        long SkinOffset,
        long SkinSize,
        string SkeletonEntryName);

    private readonly record struct PspArchiveCandidate(
        string VirtualPath,
        ArchiveAssetSource Source,
        string OutputStem,
        Ps2Skeleton Skeleton,
        string SkeletonEntryName);
}
