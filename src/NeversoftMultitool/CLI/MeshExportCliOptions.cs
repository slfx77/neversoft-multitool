using System.CommandLine;
using System.CommandLine.Invocation;
using System.Collections.Concurrent;
using System.Globalization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Script;
using Spectre.Console;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

internal static class MeshExportCliOptions
{
    private static readonly MeshModelParser Parser = new();

    /// <summary>Marks unfinished mesh prerequisites that must propagate before another input is admitted.</summary>
    internal const string PendingRetirementDataKey = "MeshExportCliOptions.PendingRetirement";

    /// <summary>Retries a marked writer's retirement before existing CLI reporting can normalize its failure.</summary>
    /// <typeparam name="TResult">The original operation result.</typeparam>
    /// <param name="operation">The unchanged parse/export operation on the CLI worker.</param>
    /// <returns>The original operation result without additional cancellation checks after publication.</returns>
    /// <exception cref="Exception">The original failure propagates; failed cleanup retains its exact owner and diagnostics.</exception>
    internal static TResult ExecuteWithInputRetirement<TResult>(Func<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            return operation();
        }
        catch (Exception failure)
        {
            if (DdxCompanionTextureCache.GetRetirement(failure) is { } retirement)
            {
                try
                {
                    retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[PendingRetirementDataKey] = retirement;
                    failure.Data["MeshExportCliOptions.RetirementCleanupFailure"] = cleanupFailure;
                }
            }
            throw;
        }
    }

    /// <summary>Reports whether normalization would discard unfinished writer or source retirement.</summary>
    /// <param name="failure">The original operation failure.</param>
    /// <returns>True when its retained prerequisites must propagate to the owning command.</returns>
    internal static bool HasPendingRetirement(Exception failure)
    {
        return failure.Data[PendingRetirementDataKey] is IAsyncDisposable;
    }

    /// <summary>Keeps a source prerequisite behind a pending writer rather than disposing it in a command's finally block.</summary>
    /// <param name="failure">The original marked failure.</param>
    /// <param name="source">The exact synchronous source owner explicitly transferred by the command.</param>
    /// <exception cref="InvalidOperationException">The failure does not carry pending writer ownership.</exception>
    internal static void RetainSourceBehindPending(Exception failure, IDisposable source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (failure.Data[PendingRetirementDataKey] is not IAsyncDisposable pending)
        {
            throw new InvalidOperationException("Source transfer requires pending mesh-writer retirement.");
        }
        failure.Data[PendingRetirementDataKey] = new MediaInputOwner(pending, new ExploreArchiveOwner(source));
    }

    /// <summary>Retains marked failures with each existing command action and retries them before a later invocation.</summary>
    /// <param name="command">The completed root or command registration, including its existing child actions.</param>
    /// <remarks>No application singleton or new navigation owner is introduced. Descriptors and original actions remain intact.</remarks>
    internal static void RetainPendingRetirements(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        foreach (var child in command.Subcommands)
        {
            RetainPendingRetirements(child);
        }
        var original = command.Action;
        if (original is not (AsynchronousCommandLineAction or SynchronousCommandLineAction))
        {
            return;
        }
        var pending = new ConcurrentDictionary<IAsyncDisposable, byte>(ReferenceEqualityComparer.Instance);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var owner in pending.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await owner.DisposeAsync().ConfigureAwait(false);
                pending.TryRemove(owner, out _);
            }
            try
            {
                return original is AsynchronousCommandLineAction asynchronous
                    ? await asynchronous.InvokeAsync(parseResult, cancellationToken).ConfigureAwait(false)
                    : ((SynchronousCommandLineAction)original).Invoke(parseResult);
            }
            catch (Exception failure)
            {
                if (failure.Data[PendingRetirementDataKey] is IAsyncDisposable retained)
                {
                    pending.TryAdd(retained, 0);
                }
                if (failure.Data[AudioCommand.PendingRetirementDataKey] is IAsyncDisposable audioInput)
                {
                    pending.TryAdd(audioInput, 0);
                }
                if (TransactionalOutputFile.GetPendingTextRetirement(failure) is { } textOutput)
                {
                    pending.TryAdd(textOutput, 0);
                }
                if (ScriptExportOperation.GetRetirement(failure) is { } scriptOutput)
                {
                    pending.TryAdd(scriptOutput, 0);
                }
                throw;
            }
        });
    }

    internal static Option<bool> CreateCollisionOverlayOption() => new("--collision-overlay")
    {
        Description = CliHelp.Get("CLI.Help.MeshCommand.Create.collisionOverlayOption.Help")
    };

    public static Option<string> CreateFormatOption()
    {
        return new Option<string>("--format")
        {
            Description = CliHelp.Get("CLI.Help.MeshExportCliOptions.CreateFormatOption.Description.Help"),
            DefaultValueFactory = _ => "glb"
        };
    }

    public static Option<string?> CreateBlenderHelperOption()
    {
        return new Option<string?>("--blender-helper")
        {
            Description = CliHelp.Get("CLI.Help.MeshExportCliOptions.CreateBlenderHelperOption.Description.Help")
        };
    }

    public static bool TryParseFormat(string? value, out MeshOutputFormat format)
    {
        switch ((value ?? "glb").Trim().ToLowerInvariant())
        {
            case "glb":
                format = MeshOutputFormat.Glb;
                return true;
            case "blend":
                format = MeshOutputFormat.Blend;
                return true;
            case "both":
                format = MeshOutputFormat.Both;
                return true;
            default:
                format = MeshOutputFormat.Glb;
                return false;
        }
    }

    /// <summary>Exports each planned input, continuing after failures and reporting confirmed outputs retained by partial exports.</summary>
    /// <param name="files">Original input files in processing order.</param>
    /// <param name="output">Root destination directory.</param>
    /// <param name="sourceKind">Game model family shared by the inputs.</param>
    /// <param name="format">Selected output writers.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="verbose">Whether to report complete per-file export results.</param>
    /// <param name="cancellationToken">Original processing token, propagated on cancellation.</param>
    /// <param name="outputStem">Optional original import stem resolver for companion lookup and output planning.</param>
    /// <param name="ps2SubFormat">Optional per-file PS2 scene layout resolver.</param>
    /// <param name="hasPlacedPsxCompanion">Optional resolver for placed PSX object companions.</param>
    /// <param name="texturePath">Optional independent texture input.</param>
    /// <param name="skeletonPath">Optional independent skeleton input.</param>
    /// <param name="ddxPath">Optional DDX texture companion.</param>
    /// <param name="psxPath">Optional PSX model companion.</param>
    /// <param name="ddmTexturePath">Optional DDM texture library.</param>
    /// <param name="worldzoneScale">Existing world coordinate scale.</param>
    /// <param name="inputRoot">Optional source root used to preserve relative folders for colliding names.</param>
    /// <returns>Zero when every input completes, or one when any input fails.</returns>
    /// <remarks>Retained writer outputs do not count a failed or canceled input as converted. Cancellation stops the batch after reporting those outputs.</remarks>
    /// <exception cref="OperationCanceledException">The original cancellation failure propagates without processing later inputs.</exception>
    public static int ExportFiles(
        IReadOnlyList<string> files,
        string output,
        ModelSourceKind sourceKind,
        MeshOutputFormat format,
        string? blenderHelperPath,
        bool verbose,
        CancellationToken cancellationToken,
        Func<string, string>? outputStem = null,
        Func<string, Ps2SceneSubFormat>? ps2SubFormat = null,
        Func<string, bool>? hasPlacedPsxCompanion = null,
        string? texturePath = null,
        string? skeletonPath = null,
        string? ddxPath = null,
        string? psxPath = null,
        string? ddmTexturePath = null,
        float worldzoneScale = 1f,
        string? inputRoot = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(output);

        var converted = 0;
        var failed = 0;
        var totalTriangles = 0;

        var plan = MeshOutputPathPlanner.Plan(
            files,
            file => outputStem?.Invoke(file) ?? Path.GetFileNameWithoutExtension(file),
            inputRoot);
        var relocated = plan.Count(static p => p.Subdirectory.Length > 0);
        if (relocated > 0)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]{relocated}[/] file(s) share an output name; " +
                "mirroring their source folders so none are overwritten.");
        }

        foreach (var (file, subdirectory, stem) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = Path.GetFileName(file);
            var fileOutput = subdirectory.Length == 0 ? output : Path.Combine(output, subdirectory);
            var publishedPaths = new List<string>();
            try
            {
                var result = ExportFile(
                    file,
                    fileOutput,
                    sourceKind,
                    format,
                    blenderHelperPath,
                    cancellationToken,
                    outputStem?.Invoke(file),
                    ps2SubFormat?.Invoke(file) ?? Ps2SceneSubFormat.None,
                    hasPlacedPsxCompanion?.Invoke(file) ?? false,
                    texturePath,
                    skeletonPath,
                    ddxPath,
                    psxPath,
                    ddmTexturePath,
                    worldzoneScale: worldzoneScale,
                    exportStem: stem,
                    onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));

                if (result.OutputPaths.Count == 0)
                {
                    throw new InvalidDataException("Mesh export produced no output.");
                }

                totalTriangles += result.Triangles;
                converted++;

                if (verbose)
                {
                    var paths = result.OutputPaths.Count > 0
                        ? string.Join(", ", result.OutputPaths.Select(Path.GetFileName))
                        : "no output";
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(fileName)}: [green]{result.Triangles:N0} triangles[/] -> {Markup.Escape(paths)}");
                }
            }
            catch (OperationCanceledException)
            {
                ReportRetainedOutputs(file, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                ReportRetainedOutputs(file, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !HasPendingRetirement(ex))
            {
                failed++;
                AnsiConsole.MarkupLine(
                    $"  {Markup.Escape(fileName)}: [red]{Markup.Escape(ex.Message)}[/]");
                ReportRetainedOutputs(file, output, publishedPaths);
            }
        }

        AnsiConsole.MarkupLine(
            $"Converted [green]{converted}[/]/{files.Count} files " +
            $"({totalTriangles:N0} triangles)" +
            (failed > 0 ? $", [red]{failed} failed[/]" : ""));
        return failed > 0 ? 1 : 0;
    }

    /// <summary>Reports only confirmed writer paths without counting a failed or canceled input as converted.</summary>
    /// <param name="file">Original source name for the existing status line.</param>
    /// <param name="output">Root destination used for relative paths.</param>
    /// <param name="publishedPaths">Copied paths from normally returned writers, retained in publication order.</param>
    /// <param name="catalog">The invoking command's catalog, or the current CLI catalog for existing callers.</param>
    internal static void ReportRetainedOutputs(string file, string output, List<string> publishedPaths,
        IStringCatalog? catalog = null)
    {
        if (publishedPaths.Count == 0)
        {
            return;
        }
        var paths = string.Join(", ", publishedPaths.Distinct(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(output, path)));
        catalog ??= CliHelp.Catalog;
        var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString("CLI.MeshExport.RetainedOutputs"),
            Markup.Escape(Path.GetFileName(file)), Markup.Escape(paths));
        AnsiConsole.MarkupLine(catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text);
    }

    /// <summary>Imports one original source and runs its selected writers, or the existing per-clip GBA operation.</summary>
    /// <param name="file">Original input file and companion root.</param>
    /// <param name="output">Destination directory.</param>
    /// <param name="sourceKind">Detected game model family.</param>
    /// <param name="format">Selected GLB, Blender or combined writers.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="cancellationToken">Original processing token.</param>
    /// <param name="outputStem">Original import stem used for companion resolution.</param>
    /// <param name="ps2SubFormat">Detected PS2 scene layout.</param>
    /// <param name="hasPlacedPsxCompanion">Whether the source has placed PSX objects.</param>
    /// <param name="texturePath">Optional independent texture input.</param>
    /// <param name="skeletonPath">Optional independent skeleton input.</param>
    /// <param name="ddxPath">Optional DDX texture companion.</param>
    /// <param name="psxPath">Optional PSX model companion.</param>
    /// <param name="ddmTexturePath">Optional DDM texture library.</param>
    /// <param name="worldzoneTimeOfDay">Selected world lighting variant.</param>
    /// <param name="worldzoneScale">Existing world coordinate scale.</param>
    /// <param name="psxLightPreset">Optional source-specific lighting preset.</param>
    /// <param name="exportStem">Independent written stem without changing companion resolution.</param>
    /// <param name="animationOptions">Original animation and clip selection.</param>
    /// <param name="worldzoneDebugDirectory">Optional world diagnostics destination.</param>
    /// <param name="includeCollisionOverlay">Whether to include the existing collision presentation.</param>
    /// <param name="onPublished">Borrowed observer of each normally returned writer result, before later writers or clips run.</param>
    /// <returns>The original complete export result, retaining existing metadata and counts.</returns>
    /// <remarks>The observer must copy any paths it needs after failure; no input, writer or source ownership transfers.</remarks>
    /// <exception cref="Exception">Original parser, writer, observer or cancellation failures propagate unchanged.</exception>
    public static MeshExportResult ExportFile(
        string file,
        string output,
        ModelSourceKind sourceKind,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken,
        string? outputStem = null,
        Ps2SceneSubFormat ps2SubFormat = Ps2SceneSubFormat.None,
        bool hasPlacedPsxCompanion = false,
        string? texturePath = null,
        string? skeletonPath = null,
        string? ddxPath = null,
        string? psxPath = null,
        string? ddmTexturePath = null,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        float worldzoneScale = 1f,
        string? psxLightPreset = null,
        string? exportStem = null,
        MeshAnimationExportOptions? animationOptions = null,
        string? worldzoneDebugDirectory = null,
        bool includeCollisionOverlay = false,
        Action<MeshExportResult>? onPublished = null)
    {
        animationOptions ??= MeshAnimationExportOptions.None;
        var stem = outputStem ?? Path.GetFileNameWithoutExtension(file);

        // GBA clips animate by morphing, and a glTF weights track addresses every
        // target of the mesh â€” so each clip is its own file rather than one
        // document carrying all 217 clips' poses at once.
        if (sourceKind == ModelSourceKind.GbaModel && GbaClipSelection(animationOptions, file) is { Count: > 0 } clips)
        {
            return ExportGbaClips(
                file, output, format, blenderHelperPath, stem, exportStem, clips,
                onPublished, cancellationToken);
        }

        var request = new MeshImportRequest
        {
            CancellationToken = cancellationToken,
            Source = new FileSystemAssetSource(file),
            FileName = Path.GetFileName(file),
            OutputStem = stem,
            SourceKind = sourceKind,
            Ps2SubFormat = ps2SubFormat,
            HasPlacedPsxCompanion = hasPlacedPsxCompanion,
            TexturePath = texturePath,
            SkeletonPath = skeletonPath,
            DdxPath = ddxPath,
            PsxPath = psxPath,
            DdmTexturePath = ddmTexturePath,
            WorldzoneTimeOfDay = worldzoneTimeOfDay,
            WorldzoneScale = worldzoneScale,
            PsxLightPreset = psxLightPreset,
            IncludeAllN64Animations = animationOptions.IncludeAllN64Animations,
            N64AnimationIndices = animationOptions.N64AnimationIndices,
            N64AnimationOneShot = animationOptions.OneShot,
            IncludeAllGbaAnimations = animationOptions.IncludeAllGbaAnimations,
            GbaAnimationIndices = animationOptions.GbaAnimationIndices,
            WorldzoneDebugDirectory = worldzoneDebugDirectory,
            IncludeCollisionOverlay = includeCollisionOverlay
        };

        return ExportRequest(
            request,
            output,
            format,
            blenderHelperPath,
            cancellationToken,
            exportStem,
            onPublished);
    }

    /// <summary>
    ///     Exports an already-authored import request. Archive-backed callers use
    ///     this seam so the parser retains the selected <see cref="AssetSource" />
    ///     and any exact prepared rig instead of being forced through a temporary
    ///     loose file.
    /// </summary>
    /// <param name="request">Borrowed original source and prepared game-specific import options.</param>
    /// <param name="output">Destination directory.</param>
    /// <param name="format">Selected output writers.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="cancellationToken">Original processing token.</param>
    /// <param name="exportStem">Optional written stem, independent of companion resolution.</param>
    /// <param name="onPublished">Borrowed observer invoked after each writer returns normally.</param>
    /// <param name="protectedSourcePaths">Captured original files checked before staged output replaces the destination.</param>
    /// <returns>The unchanged complete writer result.</returns>
    /// <exception cref="Exception">Original parser, writer, observer or cancellation failures propagate unchanged.</exception>
    public static MeshExportResult ExportRequest(
        MeshImportRequest request,
        string output,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken,
        string? exportStem = null,
        Action<MeshExportResult>? onPublished = null,
        IReadOnlyList<string?>? protectedSourcePaths = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        return ExecuteWithInputRetirement(() =>
        {
            var document = Parser.Parse(request);
            return ModelExportOperations.Execute(
                document,
                new MeshExportRequest
                {
                    OutputDirectory = output,
                    // The import stem stays the ORIGINAL name because it is the
                    // companion-lookup key (stem + ".ddx"/".lit"/"_o.ddm"/".ske.ps2").
                    // Only the written file may be renamed to break a collision.
                    OutputStem = exportStem ?? document.Name,
                    Format = format,
                    BlenderHelperPath = blenderHelperPath,
                    ProtectedSourcePaths = protectedSourcePaths ?? [],
                    WorldzoneTimeOfDay = request.WorldzoneTimeOfDay,
                    WorldzoneScale = request.WorldzoneScale,
                    CancellationToken = cancellationToken
                }, onPublished);
        });
    }

    /// <summary>
    ///     The GBA clips this run should export: every non-empty clip for
    ///     <c>--gba-animations</c>, or exactly the requested indices. Empty when
    ///     no animation was asked for, so the ordinary static path runs.
    /// </summary>
    private static IReadOnlyList<int> GbaClipSelection(MeshAnimationExportOptions options, string file)
    {
        if (options is { IncludeAllGbaAnimations: false, GbaAnimationIndices: not { Count: > 0 } })
        {
            return [];
        }

        var source = new FileSystemAssetSource(file);
        var rom = source.TryReadCompanion(GbaLevelCarver.RomEntryName);
        var clips = rom == null ? null : GbaRiderClips.TryList(rom, source.ReadBytes());
        if (clips == null)
        {
            return [];
        }

        // Only clips that really exist and really play: an out-of-range or
        // authored-empty index falls through to the ordinary static export
        // rather than producing a file named after a clip that has no frames.
        var playable = clips
            .Where(static clip => clip.TickCount > 0)
            .Select(static clip => clip.Index)
            .ToHashSet();
        if (options.IncludeAllGbaAnimations)
        {
            return [.. playable.Order()];
        }

        return [.. options.GbaAnimationIndices!.Distinct().Where(playable.Contains)];
    }

    /// <summary>Exports selected GBA clips through the portable operation with the original CLI interchange policy.</summary>
    /// <param name="file">Original model filename and filesystem companion root.</param>
    /// <param name="output">Selected destination directory.</param>
    /// <param name="format">Original GLB, Blender or combined output choice.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="stem">Original import stem.</param>
    /// <param name="exportStem">Optional independent output stem; null retains each document name.</param>
    /// <param name="clips">Selected playable native indices in existing CLI order.</param>
    /// <param name="cancellationToken">Existing processing token.</param>
    /// <param name="onPublished">Borrowed observer of each successful writer, including before later failure or cancellation.</param>
    /// <returns>All confirmed paths with metadata from the last attempted clip, preserving CLI accounting.</returns>
    /// <exception cref="Exception">The original parser, writer or cancellation failure stops the run; earlier files remain.</exception>
    private static MeshExportResult ExportGbaClips(
        string file,
        string output,
        MeshOutputFormat format,
        string? blenderHelperPath,
        string stem,
        string? exportStem,
        IReadOnlyList<int> clips,
        Action<MeshExportResult>? onPublished,
        CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        var triangles = 0;
        var materials = 0;
        var textures = 0;
        foreach (var clip in clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = ExecuteWithInputRetirement(() => GbaClipExportOperations.Execute(new GbaClipExportRequest(
                new FileSystemAssetSource(file), Path.GetFileName(file), stem, clip,
                output, exportStem, format, GltfExportIntent.Interchange, blenderHelperPath),
                onPublished, cancellationToken).Export);
            paths.AddRange(result.OutputPaths);
            triangles = result.Triangles;
            materials = result.MaterialCount;
            textures = result.TextureCount;
        }

        return new MeshExportResult
        {
            OutputPaths = paths,
            Triangles = triangles,
            MaterialCount = materials,
            TextureCount = textures
        };
    }

    public static Ps2SceneSubFormat DetectPs2SceneSubFormat(string file)
    {
        var subFormat = MeshTypeDetector.Detect(file).Ps2SubFormat;
        return subFormat == Ps2SceneSubFormat.None ? Ps2SceneSubFormat.Standard : subFormat;
    }

    /// <summary>
    ///     The output stem for a mesh file: the name with its longest known mesh
    ///     suffix removed. Superseded the three separate strip helpers that used
    ///     to disagree on compound suffixes.
    /// </summary>
    public static string StripKnownExtension(string file)
    {
        return MeshTypeDetector.GetStem(file);
    }

    /// <summary>Validates unchanged machine format tokens and localizes only the existing refusal.</summary>
    /// <param name="value">The original command-line format token.</param>
    /// <param name="format">The unchanged parsed format, or GLB on failure.</param>
    /// <param name="catalog">The invoking command's catalog, or the current CLI catalog for existing callers.</param>
    /// <returns>True for glb, blend or both; otherwise false after reporting the original refusal.</returns>
    public static bool ValidateFormat(string? value, out MeshOutputFormat format, IStringCatalog? catalog = null)
    {
        if (TryParseFormat(value, out format))
        {
            return true;
        }

        catalog ??= CliHelp.Catalog;
        var text = catalog.GetString("CLI.MeshExport.InvalidFormat");
        AnsiConsole.MarkupLine(catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text);
        return false;
    }
}
