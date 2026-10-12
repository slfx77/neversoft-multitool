using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class MeshCommand
{
    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = "Path to a supported mesh file, authored PSP .cut.psp/.pak.psp archive, or directory"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output directory for exported mesh files",
            DefaultValueFactory = _ => "TestOutput"
        };
        var texPathOption = new Option<string?>("--tex")
        {
            Description = "Explicit texture file or directory to use for texture lookup"
        };
        var skeletonOption = new Option<string?>("--ske")
        {
            Description =
                "Skeleton file or directory for PS2, Xbox, PC, GameCube, and exact THAW " +
                "Xbox 360 skin weights when compatible; Project 8/Proving Ground Xbox 360 " +
                "skins require one explicitly named exact .ske.xen file, and Project 8 PS3 " +
                "skins require one explicitly named exact .ske.ps3 file; .cut.psp/.pak.psp inputs use " +
                "their authored archive-local skeletons and reject this option"
        };
        var ddxOption = new Option<string?>("--ddx")
        {
            Description = "DDX texture archive directory for DDM files"
        };
        var psxOption = new Option<string?>("--psx")
        {
            Description = "PSX layout file or directory for placed DDM assembly"
        };
        var ddmTexturesOption = new Option<string?>("-t", "--textures")
        {
            Description = "Directory with extracted DDX texture PNGs for DDM files"
        };
        var scaleOption = new Option<float>("--scale", "--coordinate-scale", "--worldzone-scale")
        {
            Description = "Multiply exported coordinates by this positive scale for formats that support it.",
            DefaultValueFactory = _ => 1f
        };
        var worldzoneTimeOfDayOption = new Option<string>("--worldzone-time-of-day")
        {
            Description = "For THAW PS2 worldzones, choose which time-of-day layers to export: all, day, or night.",
            DefaultValueFactory = _ => "all"
        };
        var worldzoneDebugDirOption = new Option<string?>("--worldzone-debug-dir")
        {
            Description =
                "For THAW PS2 worldzones, write triage diagnostics into this directory: "
                + "per-leaf rejection reasons ({stem}.rejections.csv), emitted-leaf GS state "
                + "with texture-resolution tags ({stem}.materials.csv), and the texture "
                + "catalog debug dump. Conversion output is unchanged."
        };
        var psxLightOption = new Option<string?>("--psx-light")
        {
            Description =
                "Shade PS1 engine-lit faces with a named light rig extracted from the game "
                + "binaries (item-default, skater, skater-mars). Omitted, those faces keep their "
                + "authored colours for the viewer to light â€” the file records WHICH faces the "
                + "engine lights but never WHICH light, so the rig cannot be inferred."
        };
        var collisionOverlayOption = new Option<bool>("--collision-overlay")
        {
            Description =
                "Include a proven collision surface in supported level exports (inline PSX-lineage "
                + "level faces, THPS3 BSP triangle flags, exact-stem COL, authored THPS2X "
                + "DDM/PSX pairs, or structurally bound NGC pools including unique typed PAK "
                + "peers). Strictly gated world-scale N64 inputs can also expose their inline "
                + "collision/trigger surfaces. Off by default; ambiguous, malformed, and "
                + "structurally incompatible sources are ignored."
        };
        var n64AnimationsOption = new Option<bool>("--n64-animations")
        {
            Description =
                "Embed every direct 0x2A or compressed 0x2C clip for conservatively eligible "
                + "N64 models. Off by default because character banks can contain hundreds of clips "
                + "(use --n64-animation <n> to pick individual slots); direct tween endings default "
                + "to the PSX CycleAnim export policy, selectable with --one-shot, while N64 timing "
                + "and loop/clamp behavior remain unproven."
        };
        var pspCutAnimationsOption = new Option<bool>("--psp-cut-animations")
        {
            Description = "For a physical Remix .cut.psp, embed every authored skin's exact camera-segment clips. "
                          + "Each segment is rebased to a local timeline; this does not stitch a cinematic. Off by default."
        };
        var pspCutAnimationOption = new Option<int[]>("--psp-cut-animation")
        {
            Description = "For a physical Remix .cut.psp, embed selected numeric camera segments for their exact "
                          + "skin/rig owners. Missing object slots remain absent. Repeat to select several segments.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var n64AnimationOption = new Option<int[]>("--n64-animation")
        {
            Description =
                "Embed one specific N64 animation slot by index. Repeat the option to select "
                + "several. Unlike --n64-animations this does not pull in a character bank's "
                + "hundreds of clips. Out-of-range and undecodable slots are skipped.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var oneShotOption = new Option<bool>("--one-shot")
        {
            Description =
                "Expand tween-compressed N64 clips with the RunAnim one-shot clamp (hold the last "
                + "keyframe) instead of the default CycleAnim wrap toward frame 0. Applies to N64 "
                + "DIRECT (0x2A) clips only: `mesh` emits no PSX animation tracks (use "
                + "psx-anim-export --one-shot for those), and compressed 0x2C slots store every "
                + "frame, so they have no end-of-clip branch to select."
        };
        var gbaAnimationsOption = new Option<bool>("--gba-animations")
        {
            Description =
                "Embed every non-empty GBA skater clip (THPS2 carries 217) in the exported model "
                + "as a bone-per-vertex rig with per-tick translation keys. Off by default; the "
                + "60 ticks/s cadence is an explicit export policy (GBA video runs 59.7275 Hz)."
        };
        var gbaAnimationOption = new Option<int[]>("--gba-animation")
        {
            Description =
                "Embed one specific GBA clip by index. Repeat the option to select several. "
                + "Out-of-range and authored-empty clips are skipped.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = "Enable verbose output"
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("mesh",
            "Auto-detect and convert supported mesh files to glTF (.glb) or Blender (.blend)");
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
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelperPath = parseResult.GetValue(blenderHelperOption);

            if (!float.IsFinite(scale) || scale <= 0f)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] --scale must be a finite positive number");
                return Task.FromResult(1);
            }

            if (!TryParseWorldzoneTimeOfDay(
                    parseResult.GetValue(worldzoneTimeOfDayOption),
                    out var worldzoneTimeOfDay))
            {
                AnsiConsole.MarkupLine(
                    "[red]Error:[/] --worldzone-time-of-day must be one of: all, day, night");
                return Task.FromResult(1);
            }

            var psxLight = parseResult.GetValue(psxLightOption);
            if (!string.IsNullOrWhiteSpace(psxLight)
                && PsxEngineLight.FromName(psxLight) == null)
            {
                AnsiConsole.MarkupLine(
                    "[red]Error:[/] --psx-light must be one of: "
                    + string.Join(", ", PsxEngineLight.Presets.Keys));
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
                parseResult.GetValue(collisionOverlayOption)));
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
        bool includeCollisionOverlay = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
                animationOptions: animationOptions);
        }

        if (animationOptions.IncludeAllPspCutAnimations
            || animationOptions.PspCutAnimationIndices is { Count: > 0 })
        {
            AnsiConsole.MarkupLine("[red]Error:[/] PSP CUT animations require one physical .cut.psp input.");
            return 1;
        }

        var isSingleFile = File.Exists(input);
        var files = CollectInputFiles(input);
        if (files == null)
        {
            return 1;
        }

        var candidates = new List<MeshCandidate>();
        var skipped = new List<(string File, string Reason)>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryDetect(file, psxPath, out var candidate, out var reason))
            {
                candidates.Add(candidate);
            }
            else if (File.Exists(file))
            {
                skipped.Add((file, reason ?? "Unsupported mesh format"));
            }
        }

        if (candidates.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No supported mesh files found.[/]");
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
            $"Found [green]{candidates.Count}[/] mesh file(s)" +
            (skipped.Count > 0 ? $" ([yellow]{skipped.Count} skipped[/])" : ""));

        if (verbose && skipped.Count > 0)
        {
            foreach (var (file, reason) in skipped)
            {
                AnsiConsole.MarkupLine(
                    $"  [yellow]skip[/] {Markup.Escape(Path.GetFileName(file))}: {Markup.Escape(reason)}");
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
            AnsiConsole.MarkupLine(
                $"[yellow]{relocated}[/] file(s) share an output name; " +
                "mirroring their source folders so none are overwritten.");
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
                    throw new InvalidDataException("Mesh export produced no output.");
                }

                converted++;
                totalTriangles += result.Triangles;
                if (verbose)
                {
                    var paths = result.OutputPaths.Count > 0
                        ? string.Join(", ", result.OutputPaths.Select(Path.GetFileName))
                        : "no output";
                    AnsiConsole.MarkupLine(
                        $"  [green]ok[/] {Markup.Escape(Path.GetFileName(candidate.File))} " +
                        $"({Markup.Escape(candidate.DisplayFormat)}): {result.Triangles:N0} triangles -> {Markup.Escape(paths)}");
                }
            }
            catch (OperationCanceledException)
            {
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                AnsiConsole.MarkupLine(
                    $"  [red]error[/] {Markup.Escape(Path.GetFileName(candidate.File))}: {Markup.Escape(ex.Message)}");
                MeshExportCliOptions.ReportRetainedOutputs(candidate.File, output, publishedPaths);
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(
            $"Converted [green]{converted}[/]/{candidates.Count} files " +
            $"({totalTriangles:N0} triangles) in {stopwatch.Elapsed.TotalSeconds:F1}s" +
            (failed > 0 ? $", [red]{failed} failed[/]" : ""));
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
        CancellationToken cancellationToken)
    {
        var isCut = Path.GetFileName(input).EndsWith(".cut.psp", StringComparison.OrdinalIgnoreCase);
        var suffix = isCut ? ".cut.psp" : ".pak.psp";
        var archiveKind = isCut ? "CUT" : "PAK";
        if (!isCut && (animationOptions.IncludeAllPspCutAnimations
                       || animationOptions.PspCutAnimationIndices is { Count: > 0 }))
        {
            AnsiConsole.MarkupLine(
                "[red]Error:[/] PSP animation attachment is currently proven only for Remix CUT owners.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(skeletonPath))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] --ske cannot be used with a {suffix} input; " +
                "authored ownership selects each exact archive-local skeleton.");
            return 1;
        }

        if (BitConverter.SingleToInt32Bits(coordinateScale)
            != BitConverter.SingleToInt32Bits(1f))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] {suffix} authored skinning requires --scale 1; " +
                "a scaled PSP mesh cannot retain its exact skin binding.");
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
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {Markup.Escape(Path.GetFileName(input))} " +
                    $"is not a valid root PSP {suffix} archive.");
                return 1;
            }

            PspCutSkinRigResolver.Map? cutMap = null;
            PspPakSkinRigResolver.Map? pakMap = null;
            var hasOwnership = isCut
                ? PspCutSkinRigResolver.TryRead(backend, out cutMap) && cutMap != null
                : PspPakSkinRigResolver.TryRead(backend, out pakMap) && pakMap != null;
            if (!hasOwnership)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {Markup.Escape(Path.GetFileName(input))} " +
                    $"has no valid authored PSP {archiveKind} ownership table.");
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
                AnsiConsole.MarkupLine(
                    $"[yellow]No authored PSP skin/skeleton bindings found in " +
                    $"{Markup.Escape(Path.GetFileName(input))}.[/]");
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
                    AnsiConsole.MarkupLine(
                        $"  [red]error[/] {Markup.Escape(binding.SkinEntryName)}: " +
                        "authored skin entry is not unique");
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
                        AnsiConsole.MarkupLine(
                            $"  [red]error[/] {Markup.Escape(skinEntry.Name)}: " +
                            "invalid PSP GE skin payload");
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
                        AnsiConsole.MarkupLine(
                            $"  [red]error[/] {Markup.Escape(skinEntry.Name)}: " +
                            "authored skeleton is invalid or incompatible");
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
                    AnsiConsole.MarkupLine(
                        $"  [red]error[/] {Markup.Escape(skinEntry.Name)}: " +
                        Markup.Escape(ex.Message));
                }
            }

            if (candidates.Count == 0)
            {
                AnsiConsole.MarkupLine(
                    $"[yellow]No exportable authored PSP skin/skeleton pairs found in " +
                    $"{Markup.Escape(Path.GetFileName(input))}.[/]");
                return 1;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(output);
            AnsiConsole.MarkupLine(
                $"Found [green]{candidates.Count}[/] authored PSP skin/skeleton pair(s)" +
                (failed > 0 ? $" ([red]{failed} invalid[/])" : ""));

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
                AnsiConsole.MarkupLine(
                    $"[yellow]{relocated}[/] entry/entries share an output name; " +
                    "separating them so none are overwritten.");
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
                        throw new InvalidDataException("Mesh export produced no output.");
                    }

                    converted++;
                    totalTriangles += result.Triangles;
                    if (verbose)
                    {
                        var paths = string.Join(", ", result.OutputPaths.Select(Path.GetFileName));
                        AnsiConsole.MarkupLine(
                            $"  [green]ok[/] {Markup.Escape(candidate.Source.EntryName)} " +
                            $"(PSP {archiveKind} authored rig): {result.Triangles:N0} triangles -> " +
                            Markup.Escape(paths));
                    }
                }
                catch (OperationCanceledException)
                {
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths);
                    throw;
                }
                catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
                {
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths);
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
                {
                    failed++;
                    AnsiConsole.MarkupLine(
                        $"  [red]error[/] {Markup.Escape(candidate.Source.EntryName)}: " +
                        Markup.Escape(ex.Message));
                    MeshExportCliOptions.ReportRetainedOutputs(candidate.Source.EntryName, output, publishedPaths);
                }
            }

            AnsiConsole.MarkupLine(
                $"Converted [green]{converted}[/]/{bindings.Length} authored PSP pairs " +
                $"({totalTriangles:N0} triangles)" +
                (failed > 0 ? $", [red]{failed} failed[/]" : ""));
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
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Unable to read {Markup.Escape(Path.GetFileName(input))}: " +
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

    private static List<string>? CollectInputFiles(string input)
    {
        if (File.Exists(input))
        {
            return [input];
        }

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Path not found: {Markup.Escape(input)}");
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
        out string? reason)
    {
        candidate = default;
        var route = MeshTypeDetector.Detect(file);
        if (!route.IsSupported)
        {
            reason = route.UnsupportedReason ?? "Unrecognized mesh extension";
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
