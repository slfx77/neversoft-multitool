using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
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
        var entryOption = new Option<string?>("--entry")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.entryOption.Help")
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
        var collisionOverlayOption = MeshExportCliOptions.CreateCollisionOverlayOption();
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
        var ndsAnimationOption = new Option<int?>("--nds-animation")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.ndsAnimationOption.Help")
        };
        var zodiacAnimationOption = new Option<int?>("--zodiac-animation")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.zodiacAnimationOption.Help")
        };
        var zodiacOutfitOption = new Option<int?>("--zodiac-outfit")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.zodiacOutfitOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.verboseOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("mesh",
            CliHelp.Get("CLI.Help.MeshCommand.Create.command.Help"));
        command.Subcommands.Add(MeshInspectionCommand.CreateInfo());
        command.Subcommands.Add(MeshInspectionCommand.CreateFormats());
        command.Subcommands.Add(MeshInspectionCommand.CreateDump());
        command.Subcommands.Add(SkaterMeshCommand.Create());
        command.Subcommands.Add(LevelMeshCommand.Create());
        command.Subcommands.Add(Ps2ShadowPacketCommand.Create());
        command.Arguments.Add(inputArgument);
        command.Options.Add(entryOption);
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
        command.Options.Add(ndsAnimationOption);
        command.Options.Add(zodiacAnimationOption);
        command.Options.Add(zodiacOutfitOption);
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
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.InvalidScale");
                return Task.FromResult(1);
            }

            if (!TryParseWorldzoneTimeOfDay(
                    parseResult.GetValue(worldzoneTimeOfDayOption),
                    out var worldzoneTimeOfDay))
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.InvalidWorldzoneTimeOfDay");
                return Task.FromResult(1);
            }

            var psxLight = parseResult.GetValue(psxLightOption);
            if (!string.IsNullOrWhiteSpace(psxLight)
                && PsxEngineLight.FromName(psxLight) == null)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.InvalidPsxLight",
                    Markup.Escape(string.Join(", ", PsxEngineLight.Presets.Keys)));
                return Task.FromResult(1);
            }

            var entry = parseResult.GetValue(entryOption);
            var ndsAnimationIndex = parseResult.GetValue(ndsAnimationOption);
            var zodiacOutfit = parseResult.GetValue(zodiacOutfitOption);
            if (parseResult.GetValue(zodiacAnimationOption) is { } zodiacAnimationIndex)
            {
                if (ndsAnimationIndex is not null || animationOptions != MeshAnimationExportOptions.None ||
                    entry is not null || texPath is not null || skeletonPath is not null ||
                    ddxPath is not null || psxPath is not null || ddmTexturePath is not null || psxLight is not null ||
                    scale != 1f || worldzoneTimeOfDay != WorldzoneTimeOfDay.All ||
                    parseResult.GetValue(worldzoneDebugDirOption) is not null || parseResult.GetValue(collisionOverlayOption))
                {
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.ZodiacAnimationIncompatibleOptions");
                    return Task.FromResult(1);
                }

                return Task.FromResult(ZodiacRiderMeshExport.Execute(input, zodiacAnimationIndex, zodiacOutfit ?? 0,
                    output, format, blenderHelperPath, catalog, cancellationToken));
            }

            if (zodiacOutfit is not null)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.ZodiacOutfitRequiresAnimation");
                return Task.FromResult(1);
            }

            if (ndsAnimationIndex.HasValue || (entry is not null && input.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)))
            {
                if (animationOptions != MeshAnimationExportOptions.None || texPath is not null || skeletonPath is not null ||
                    ddxPath is not null || psxPath is not null || ddmTexturePath is not null || psxLight is not null ||
                    scale != 1f || worldzoneTimeOfDay != WorldzoneTimeOfDay.All ||
                    parseResult.GetValue(worldzoneDebugDirOption) is not null || parseResult.GetValue(collisionOverlayOption))
                {
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.NdsAnimationIncompatibleOptions");
                    return Task.FromResult(1);
                }

                return Task.FromResult(NdsMeshEntryExport.Execute(input, entry,
                    ndsAnimationIndex, output, format, blenderHelperPath, catalog, cancellationToken));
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
                parseResult.GetValue(collisionOverlayOption), catalog, entry));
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
        IStringCatalog? catalog = null,
        string? entry = null)
    {
        return NdsCartridgeInputs.Run(inputs => ExecuteWithArchiveInputs(
            input, output, texturePath, skeletonPath, ddxPath, psxPath, ddmTexturePath, coordinateScale,
            worldzoneTimeOfDay, psxLightPreset, verbose, format, blenderHelperPath, animationOptions,
            cancellationToken, worldzoneDebugDirectory, includeCollisionOverlay, catalog, entry, inputs));
    }

    private static int ExecuteWithArchiveInputs(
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
        string? worldzoneDebugDirectory,
        bool includeCollisionOverlay,
        IStringCatalog? catalog,
        string? entry,
        List<IAsyncDisposable> retainedInputs)
    {
        cancellationToken.ThrowIfCancellationRequested();
        catalog ??= CliHelp.Catalog;
        if (entry is null && PspArchiveMeshExport.IsPhysicalArchive(input))
        {
            return PspArchiveMeshExport.Execute(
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
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.PspCutInputRequired");
            return 1;
        }

        if (entry is not null)
        {
            return MeshArchiveEntryExport.Execute(input, entry, output, format, blenderHelperPath, coordinateScale,
                includeCollisionOverlay, texturePath, skeletonPath, catalog, cancellationToken);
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
            else if (!ScanArchiveWorldzones(file, candidates, retainedInputs, cancellationToken) && File.Exists(file))
            {
                skipped.Add((file, reason ?? catalog.GetString("CLI.Mesh.UnsupportedFormat")));
            }
        }

        if (candidates.Count == 0)
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.NoSupportedFiles");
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
            CliHelp.Markup(catalog, "CLI.Mesh.FoundFiles", candidates.Count) +
            (skipped.Count > 0 ? CliHelp.Markup(catalog, "CLI.Mesh.SkippedSuffix", skipped.Count) : ""));

        if (verbose && skipped.Count > 0)
        {
            foreach (var (file, reason) in skipped)
            {
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.SkippedFile", Markup.Escape(Path.GetFileName(file)),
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
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.RelocatedFiles", relocated);
        }

        foreach (var (file, subdirectory, exportStem) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var candidate = byFile[file];
            var publishedPaths = new List<string>();
            var destination = subdirectory.Length == 0 ? output : Path.Combine(output, subdirectory);
            var displayName = candidate.ArchiveSource?.DisplayName ?? Path.GetFileName(candidate.File);
            try
            {
                var result = candidate.ArchiveSource is { } source
                    ? MeshExportCliOptions.ExportRequest(new MeshImportRequest
                    {
                        Source = source,
                        FileName = source.EntryName,
                        OutputStem = candidate.OutputStem,
                        SourceKind = candidate.SourceKind,
                        Ps2SubFormat = candidate.Ps2SubFormat,
                        WorldzoneScale = coordinateScale,
                        WorldzoneTimeOfDay = worldzoneTimeOfDay,
                        WorldzoneDebugDirectory = worldzoneDebugDirectory,
                        IncludeCollisionOverlay = includeCollisionOverlay,
                        CancellationToken = cancellationToken
                    }, destination, format, blenderHelperPath, cancellationToken, exportStem,
                        publication => publishedPaths.AddRange(publication.OutputPaths),
                        protectedSourcePaths: [source.Backend.DisplayPath])
                    : MeshExportCliOptions.ExportFile(
                    candidate.File,
                    destination,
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
                    CliHelp.WriteMarkup(catalog, "CLI.Mesh.ConvertedFile", Markup.Escape(displayName),
                        Markup.Escape(candidate.DisplayFormat), result.Triangles, Markup.Escape(paths));
                }
            }
            catch (OperationCanceledException)
            {
                MeshExportCliOptions.ReportRetainedOutputs(displayName, output, publishedPaths, catalog);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                MeshExportCliOptions.ReportRetainedOutputs(displayName, output, publishedPaths, catalog);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                CliHelp.WriteMarkup(catalog, "CLI.Mesh.FileError", Markup.Escape(displayName),
                    Markup.Escape(ex.Message));
                MeshExportCliOptions.ReportRetainedOutputs(displayName, output, publishedPaths, catalog);
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(
            CliHelp.Markup(catalog, "CLI.Mesh.Summary", converted, candidates.Count, totalTriangles,
                stopwatch.Elapsed.TotalSeconds) +
            (failed > 0 ? CliHelp.Markup(catalog, "CLI.Mesh.FailedSuffix", failed) : ""));
        return failed > 0 ? 1 : 0;
    }

    private static List<string>? CollectInputFiles(string input, IStringCatalog catalog)
    {
        if (File.Exists(input))
        {
            return [input];
        }

        if (!Directory.Exists(input))
        {
            CliHelp.WriteMarkup(catalog, "CLI.Mesh.PathNotFound", Markup.Escape(input));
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
        return MeshTypeDetector.IsMeshCandidate(name) || MeshTypeDetector.IsWorldzoneCandidate(name)
            || name.EndsWith(MeshTypeDetector.PcWorldzoneSuffix, StringComparison.OrdinalIgnoreCase) || IsWorldzoneArchive(name);
    }

    private static bool IsWorldzoneArchive(string name) =>
        name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pre", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pkr", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pak.ps2", StringComparison.OrdinalIgnoreCase);

    private static bool ScanArchiveWorldzones(string file, List<MeshCandidate> candidates,
        List<IAsyncDisposable> retainedInputs, CancellationToken token)
    {
        if (!IsWorldzoneArchive(file) || ArchiveAssetBackend.TryOpen(file) is not { } archive)
        {
            return false;
        }

        retainedInputs.Add(new ExploreArchiveOwner(archive.FileSystem));
        var before = candidates.Count;
        for (var ordinal = 0; ordinal < archive.Entries.Count; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            var entry = archive.Entries[ordinal];
            if (!entry.Name.EndsWith(".pak.ps2", StringComparison.OrdinalIgnoreCase)
                && !entry.Name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = archive.ReadEntryBytes(entry);
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                token.ThrowIfCancellationRequested();
                continue;
            }

            if (Ps2WorldzoneDetection.IsWorldzonePak(bytes))
            {
                var stem = MeshTypeDetector.GetStem(entry.Name);
                var planningPath = Path.Combine(file, $"entry-{ordinal:D6}", stem);
                candidates.Add(new MeshCandidate(planningPath, ModelSourceKind.Ps2Worldzone, stem,
                    "THAW PS2 Worldzone", Ps2SceneSubFormat.PakWorldzone,
                    ArchiveSource: new ArchiveAssetSource(archive, entry)));
            }
        }

        return candidates.Count > before;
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

    internal static bool TryParseWorldzoneTimeOfDay(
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

    private readonly record struct MeshCandidate(
        string File,
        ModelSourceKind SourceKind,
        string OutputStem,
        string DisplayFormat,
        Ps2SceneSubFormat Ps2SubFormat = Ps2SceneSubFormat.None,
        bool HasPlacedPsxCompanion = false,
        ArchiveAssetSource? ArchiveSource = null);
}
