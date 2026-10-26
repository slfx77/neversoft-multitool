using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class MeshCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var texPathOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.texPathOption.Help")
        };
        var skeletonOption = new Option<string?>("--ske")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.skeletonOption.Help")
        };
        var ddxOption = new Option<string?>("--ddx")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.ddxOption.Help")
        };
        var psxOption = new Option<string?>("--psx")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.psxOption.Help")
        };
        var ddmTexturesOption = new Option<string?>("-t", "--textures")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.ddmTexturesOption.Help")
        };
        var scaleOption = new Option<float>("--scale", "--coordinate-scale", "--worldzone-scale")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.scaleOption.Help"),
            DefaultValueFactory = _ => 1f
        };
        var worldzoneTimeOfDayOption = new Option<string>("--worldzone-time-of-day")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.worldzoneTimeOfDayOption.Help"),
            DefaultValueFactory = _ => "all"
        };
        var worldzoneDebugDirOption = new Option<string?>("--worldzone-debug-dir")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.worldzoneDebugDirOption.Help")
        };
        var psxLightOption = new Option<string?>("--psx-light")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.psxLightOption.Help")
        };
        var collisionOverlayOption = new Option<bool>("--collision-overlay")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.collisionOverlayOption.Help")
        };
        var n64AnimationsOption = new Option<bool>("--n64-animations")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.n64AnimationsOption.Help")
        };
        var pspCutAnimationsOption = new Option<bool>("--psp-cut-animations")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.pspCutAnimationsOption.Help")
        };
        var pspCutAnimationOption = new Option<int[]>("--psp-cut-animation")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.pspCutAnimationOption.Help"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var n64AnimationOption = new Option<int[]>("--n64-animation")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.n64AnimationOption.Help"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var oneShotOption = new Option<bool>("--one-shot")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.oneShotOption.Help")
        };
        var gbaAnimationsOption = new Option<bool>("--gba-animations")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.gbaAnimationsOption.Help")
        };
        var gbaAnimationOption = new Option<int[]>("--gba-animation")
        {
            Description =
                CliHelp.Get("CLI.Help.MeshCommand.Create.gbaAnimationOption.Help"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.verboseOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("mesh",
            CliHelp.Get("CLI.Help.MeshCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(texPathOption);
        command.Options.Add(skeletonOption);
        command.Options.Add(ddxOption);
        command.Options.Add(psxOption);
        command.Options.Add(ddmTexturesOption);
        command.Options.Add(scaleOption);
        command.Options.Add(worldzoneTimeOfDayOption);
        command.Options.Add(worldzoneDebugDirOption);
        command.Options.Add(psxLightOption);
        command.Options.Add(collisionOverlayOption);
        command.Options.Add(n64AnimationsOption);
        command.Options.Add(pspCutAnimationsOption);
        command.Options.Add(pspCutAnimationOption);
        command.Options.Add(n64AnimationOption);
        command.Options.Add(oneShotOption);
        command.Options.Add(gbaAnimationsOption);
        command.Options.Add(gbaAnimationOption);
        command.Options.Add(verboseOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var texPath = parseResult.GetValue(texPathOption);
            var skeletonPath = parseResult.GetValue(skeletonOption);
            var ddxPath = parseResult.GetValue(ddxOption);
            var psxPath = parseResult.GetValue(psxOption);
            var ddmTexturePath = parseResult.GetValue(ddmTexturesOption);
            var scale = parseResult.GetValue(scaleOption);
            var verbose = parseResult.GetValue(verboseOption);
            var animationOptions = new MeshAnimationExportOptions(
                parseResult.GetValue(n64AnimationsOption),
                parseResult.GetValue(n64AnimationOption) is { Length: > 0 } selected
                    ? selected
                    : null,
                parseResult.GetValue(oneShotOption),
                parseResult.GetValue(gbaAnimationsOption),
                parseResult.GetValue(gbaAnimationOption) is { Length: > 0 } gbaSelected
                    ? gbaSelected
                    : null)
            {
                IncludeAllPspCutAnimations = parseResult.GetValue(pspCutAnimationsOption),
                PspCutAnimationIndices = parseResult.GetValue(pspCutAnimationOption) is { Length: > 0 } pspSelected
                    ? pspSelected
                    : null
            };
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format, catalog))
            {
                return Task.FromResult(1);
            }

            var blenderHelperPath = parseResult.GetValue(blenderHelperOption);

            if (!float.IsFinite(scale) || scale <= 0f)
            {
                WriteMessage(catalog, "CLI.Mesh.InvalidScale");
                return Task.FromResult(1);
            }

            if (!TryParseWorldzoneTimeOfDay(
                    parseResult.GetValue(worldzoneTimeOfDayOption),
                    out var worldzoneTimeOfDay))
            {
                WriteMessage(catalog, "CLI.Mesh.InvalidWorldzoneTimeOfDay");
                return Task.FromResult(1);
            }

            var psxLight = parseResult.GetValue(psxLightOption);
            if (!string.IsNullOrWhiteSpace(psxLight)
                && PsxEngineLight.FromName(psxLight) == null)
            {
                WriteMessage(catalog, "CLI.Mesh.InvalidPsxLight",
                    Markup.Escape(string.Join(", ", PsxEngineLight.Presets.Keys)));
                return Task.FromResult(1);
            }

            return Task.FromResult(Execute(
                input,
                output,
                texPath,
                skeletonPath,
                ddxPath,
                psxPath,
                ddmTexturePath,
                scale,
                worldzoneTimeOfDay,
                psxLight,
                verbose,
                format,
                blenderHelperPath,
                animationOptions,
                cancellationToken,
                parseResult.GetValue(worldzoneDebugDirOption),
                parseResult.GetValue(collisionOverlayOption), catalog));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        string? texturePath,
        string? skeletonPath,
        string? ddxPath,
        string? psxPath,
        string? ddmTexturePath,
        float coordinateScale,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        string? psxLightPreset,
        bool verbose,
        MeshOutputFormat format,
        string? blenderHelperPath,
        MeshAnimationExportOptions animationOptions,
        CancellationToken cancellationToken,
        string? worldzoneDebugDirectory = null,
        bool includeCollisionOverlay = false,
        IStringCatalog? catalog = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        catalog ??= CliHelp.Catalog;
        if (IsPhysicalPspArchive(input))
        {
            return ExecutePspArchive(
                input,
                output,
                texturePath,
                skeletonPath,
                coordinateScale,
                verbose,
                format,
                blenderHelperPath,
                cancellationToken: cancellationToken,
                includeCollisionOverlay: includeCollisionOverlay,
                animationOptions: animationOptions,
                catalog: catalog);
        }

        if (animationOptions.IncludeAllPspCutAnimations
            || animationOptions.PspCutAnimationIndices is { Count: > 0 })
        {
            WriteMessage(catalog, "CLI.Mesh.PspCutInputRequired");
            return 1;
        }

        var isSingleFile = File.Exists(input);
        var files = CollectInputFiles(input, catalog);
        if (files == null)
        {
            return 1;
        }

        var candidates = new List<MeshCandidate>();
        var skipped = new List<(string File, string Reason)>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryDetect(file, psxPath, out var candidate, out var reason, catalog))
            {
                candidates.Add(candidate);
            }
            else if (File.Exists(file))
            {
                skipped.Add((file, reason ?? catalog.GetString("CLI.Mesh.UnsupportedFormat")));
            }
        }

        if (candidates.Count == 0)
        {
            WriteMessage(catalog, "CLI.Mesh.NoSupportedFiles");
            if (files.Count == 1 && skipped.Count == 1)
            {
                AnsiConsole.MarkupLine(
                    $"  {Markup.Escape(Path.GetFileName(skipped[0].File))}: {Markup.Escape(skipped[0].Reason)}");
            }

            return isSingleFile ? 1 : 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine(
            FormatMessage(catalog, "CLI.Mesh.FoundFiles", candidates.Count) +
            (skipped.Count > 0 ? FormatMessage(catalog, "CLI.Mesh.SkippedSuffix", skipped.Count) : ""));

        if (verbose && skipped.Count > 0)
        {
            foreach (var (file, reason) in skipped)
            {
                WriteMessage(catalog, "CLI.Mesh.SkippedFile", Markup.Escape(Path.GetFileName(file)),
                    Markup.Escape(reason));
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var failed = 0;
        var totalTriangles = 0;

        // Game trees reuse asset names heavily, so a flat output would silently
        // overwrite. Only colliding stems are relocated; everything else keeps
        // the flat layout.
        var byFile = candidates.ToDictionary(static c => c.File, StringComparer.OrdinalIgnoreCase);
        var plan = MeshOutputPathPlanner.Plan(
            [.. candidates.Select(static c => c.File)],
            file => byFile[file].OutputStem,
            Directory.Exists(input) ? input : null);
        var relocated = plan.Count(static p => p.Subdirectory.Length > 0);
        if (relocated > 0)
        {
            WriteMessage(catalog, "CLI.Mesh.RelocatedFiles", relocated);
        }

        foreach (var (file, subdirectory, exportStem) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var candidate = byFile[file];
            var publishedPaths = new List<string>();
            try
            {
                var result = MeshExportCliOptions.ExportFile(
                    candidate.File,
                    subdirectory.Length == 0 ? output : Path.Combine(output, subdirectory),
                    candidate.SourceKind,
                    format,
                    blenderHelperPath,
                    cancellationToken,
                    candidate.OutputStem,
                    candidate.Ps2SubFormat,
                    candidate.HasPlacedPsxCompanion,
                    texturePath,
                    skeletonPath,
                    ddxPath,
                    psxPath,
                    ddmTexturePath,
                    worldzoneTimeOfDay,
                    coordinateScale,
                    psxLightPreset,
                    exportStem,
                    animationOptions,
                    worldzoneDebugDirectory,
                    includeCollisionOverlay,
                    onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));

                if (result.OutputPaths.Count == 0)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Mesh.NoOutput"));
                }

                converted++;
                totalTriangles += result.Triangles;
                if (verbose)
                {
                    var paths = result.OutputPaths.Count > 0
                        ? string.Join(", ", result.OutputPaths.Select(Path.GetFileName))
                        : catalog.GetString("CLI.Mesh.NoOutputLabel");
                    WriteMessage(catalog, "CLI.Mesh.ConvertedFile", Markup.Escape(Path.GetFileName(candidate.File)),
                        Markup.Escape(candidate.DisplayFormat), result.Triangles, Markup.Escape(paths));
                }
            }
            catch (OperationCanceledException)
            {
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths, catalog);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths, catalog);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                WriteMessage(catalog, "CLI.Mesh.FileError", Markup.Escape(Path.GetFileName(candidate.File)),
                    Markup.Escape(ex.Message));
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths, catalog);
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(
            FormatMessage(catalog, "CLI.Mesh.Summary", converted, candidates.Count, totalTriangles,
                stopwatch.Elapsed.TotalSeconds) +
            (failed > 0 ? FormatMessage(catalog, "CLI.Mesh.FailedSuffix", failed) : ""));
        return failed > 0 ? 1 : 0;
    }

    /// <summary>
    ///     Converts only the archive-local skin/rig relationships explicitly
    ///     authored by a physical Remix .cut.psp or Project 8 .pak.psp. This is
    ///     separate from ordinary mesh/archive discovery: directory scans do
    ///     not implicitly enumerate these containers or choose nearby rigs.
    /// </summary>
    /// <returns>Zero when all authored pairs complete; one for rejected inputs or any failed pair.</returns>
    /// <remarks>Confirmed writer outputs remain reported on later failure or cancellation; archive ownership always retires in the finally block.</remarks>
    /// <exception cref="OperationCanceledException">The original cancellation exception propagates after reporting retained outputs.</exception>
    private static int ExecutePspArchive(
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
            WriteMessage(catalog, "CLI.Mesh.PspAnimationOwnerRequired");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(skeletonPath))
        {
            WriteMessage(catalog, "CLI.Mesh.PspExternalSkeletonRejected", suffix);
            return 1;
        }

        if (BitConverter.SingleToInt32Bits(coordinateScale)
            != BitConverter.SingleToInt32Bits(1f))
        {
            WriteMessage(catalog, "CLI.Mesh.PspScaleRejected", suffix);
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
                WriteMessage(catalog, "CLI.Mesh.InvalidPspArchive", Markup.Escape(Path.GetFileName(input)), suffix);
                return 1;
            }

            PspCutSkinRigResolver.Map? cutMap = null;
            PspPakSkinRigResolver.Map? pakMap = null;
            var hasOwnership = isCut
                ? PspCutSkinRigResolver.TryRead(backend, out cutMap) && cutMap != null
                : PspPakSkinRigResolver.TryRead(backend, out pakMap) && pakMap != null;
            if (!hasOwnership)
            {
                WriteMessage(catalog, "CLI.Mesh.MissingPspOwnership", Markup.Escape(Path.GetFileName(input)), archiveKind);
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
                WriteMessage(catalog, "CLI.Mesh.NoPspBindings", Markup.Escape(Path.GetFileName(input)));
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
                    WriteMessage(catalog, "CLI.Mesh.AmbiguousPspSkin", Markup.Escape(binding.SkinEntryName));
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
                        WriteMessage(catalog, "CLI.Mesh.InvalidPspSkin", Markup.Escape(skinEntry.Name));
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
                        WriteMessage(catalog, "CLI.Mesh.IncompatiblePspSkeleton", Markup.Escape(skinEntry.Name));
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
                    WriteMessage(catalog, "CLI.Mesh.FileError", Markup.Escape(skinEntry.Name), Markup.Escape(ex.Message));
                }
            }

            if (candidates.Count == 0)
            {
                WriteMessage(catalog, "CLI.Mesh.NoPspPairs", Markup.Escape(Path.GetFileName(input)));
                return 1;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(output);
            AnsiConsole.MarkupLine(
                FormatMessage(catalog, "CLI.Mesh.FoundPspPairs", candidates.Count) +
                (failed > 0 ? FormatMessage(catalog, "CLI.Mesh.InvalidPspSuffix", failed) : ""));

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
                WriteMessage(catalog, "CLI.Mesh.RelocatedPspEntries", relocated);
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
                        WriteMessage(catalog, "CLI.Mesh.ConvertedPspFile", Markup.Escape(candidate.Source.EntryName),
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
                    WriteMessage(catalog, "CLI.Mesh.FileError", Markup.Escape(candidate.Source.EntryName),
                        Markup.Escape(ex.Message));
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths, catalog);
                }
            }

            AnsiConsole.MarkupLine(
                FormatMessage(catalog, "CLI.Mesh.PspSummary", converted, bindings.Length, totalTriangles) +
                (failed > 0 ? FormatMessage(catalog, "CLI.Mesh.FailedSuffix", failed) : ""));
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
            WriteMessage(catalog, "CLI.Mesh.ArchiveReadError", Markup.Escape(Path.GetFileName(input)),
                Markup.Escape(ex.Message));
            return 1;
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    private static bool IsPhysicalPspArchive(string input)
    {
        return File.Exists(input)
               && (Path.GetFileName(input).EndsWith(".cut.psp", StringComparison.OrdinalIgnoreCase)
                   || Path.GetFileName(input).EndsWith(".pak.psp", StringComparison.OrdinalIgnoreCase));
    }

    private static List<string>? CollectInputFiles(string input, IStringCatalog catalog)
    {
        if (File.Exists(input))
        {
            return [input];
        }

        if (!Directory.Exists(input))
        {
            WriteMessage(catalog, "CLI.Mesh.PathNotFound", Markup.Escape(input));
            return null;
        }

        return Directory.GetFiles(input, "*.*", SearchOption.AllDirectories)
            .Where(IsPotentialMeshFile)
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsPotentialMeshFile(string path)
    {
        var name = Path.GetFileName(path);
        return MeshTypeDetector.IsMeshCandidate(name) || MeshTypeDetector.IsWorldzoneCandidate(name);
    }

    private static bool TryDetect(
        string file,
        string? psxPath,
        out MeshCandidate candidate,
        out string? reason,
        IStringCatalog catalog)
    {
        candidate = default;
        var route = MeshTypeDetector.Detect(file);
        if (!route.IsSupported)
        {
            reason = route.UnsupportedReason ?? catalog.GetString("CLI.Mesh.UnrecognizedExtension");
            return false;
        }

        reason = null;
        candidate = new MeshCandidate(
            file,
            MeshTypeDetector.ToSourceKind(route.Kind),
            OutputStemFor(file, route),
            route.DisplayFormat ?? route.Kind.ToString(),
            route.Ps2SubFormat,
            route.Kind == MeshFileKind.Ddm && FindsPlacedPsxCompanion(file, psxPath));
        return true;
    }

    /// <summary>
    ///     A carved N64 bundle takes the shared N64 stem rule (slot plus the
    ///     recovered PS1 name); everything else uses the plain stem rule.
    /// </summary>
    private static string OutputStemFor(string file, in MeshFileRoute route)
    {
        return route.Kind == MeshFileKind.N64Model
            ? MeshTypeDetector.GetN64BundleStem(file)
            : MeshTypeDetector.GetStem(file);
    }

    private static bool FindsPlacedPsxCompanion(string file, string? psxPath)
    {
        return psxPath != null
               || HasSibling(file, Path.GetFileNameWithoutExtension(file), ".psx");
    }

    private static bool HasSibling(string file, string stem, string extension)
    {
        var dir = Path.GetDirectoryName(file);
        return dir != null && File.Exists(Path.Combine(dir, stem + extension));
    }

    private static bool TryParseWorldzoneTimeOfDay(
        string? value,
        out WorldzoneTimeOfDay timeOfDay)
    {
        switch ((value ?? "all").Trim().ToLowerInvariant())
        {
            case "all":
                timeOfDay = WorldzoneTimeOfDay.All;
                return true;
            case "day":
                timeOfDay = WorldzoneTimeOfDay.Day;
                return true;
            case "night":
                timeOfDay = WorldzoneTimeOfDay.Night;
                return true;
            default:
                timeOfDay = default;
                return false;
        }
    }

    /// <summary>Formats authored captions using the original numeric culture and safe pseudo-localization delimiters.</summary>
    /// <param name="catalog">The catalog captured for this command invocation.</param>
    /// <param name="key">The existing presentation resource key.</param>
    /// <param name="arguments">Original values, with untrusted markup already escaped.</param>
    /// <returns>Localized markup without changing paths, diagnostics or machine identifiers.</returns>
    private static string FormatMessage(IStringCatalog catalog, string key, params object?[] arguments)
    {
        var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);
        return catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text;
    }

    /// <summary>Writes one localized caption through the existing console.</summary>
    /// <param name="catalog">The catalog captured for this command invocation.</param>
    /// <param name="key">The composite-format resource key.</param>
    /// <param name="arguments">Original values, with untrusted markup already escaped.</param>
    private static void WriteMessage(IStringCatalog catalog, string key, params object?[] arguments) =>
        AnsiConsole.MarkupLine(FormatMessage(catalog, key, arguments));

    private readonly record struct MeshCandidate(
        string File,
        ModelSourceKind SourceKind,
        string OutputStem,
        string DisplayFormat,
        Ps2SceneSubFormat Ps2SubFormat = Ps2SceneSubFormat.None,
        bool HasPlacedPsxCompanion = false);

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
