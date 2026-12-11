using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

/// <summary>
///     Sequential batch operations over the merged tab's CHECKED file entries:
///     Convert (the loop that used to live in ConvertButton_Click), batch PNG
///     renders, and batch GIF renders (headless rasterizer, skipping GLBs with
///     no animation clips). Uses the tab-wide operation coordinator for the
///     Convert↔Cancel swap and progress surface.
/// </summary>
/// <param name="operationCoordinator">The pane's existing operation and presentation owner.</param>
/// <param name="dispatcher">The pane's dispatcher for existing row and progress updates.</param>
/// <param name="captureInputFailure">Captures the admitted export action's stable failed-input receiver.</param>
internal sealed class MeshConverterTabBatchRunner(
    MeshConverterTabOperationCoordinator operationCoordinator,
    DispatcherQueue dispatcher,
    Func<Action<Exception>> captureInputFailure)
{
    /// <summary>Converts the captured checked rows through Shared sequencing and reconciles confirmed output before retirement.</summary>
    /// <param name="entries">The original checked rows; later filtering or source replacement cannot change this input plan.</param>
    /// <param name="outputDir">The captured output destination.</param>
    /// <param name="worldzoneTimeOfDay">The existing world variant selection.</param>
    /// <param name="worldzoneScale">The existing world coordinate scale.</param>
    /// <param name="outputFormat">The requested existing export format.</param>
    /// <param name="singleOutputStem">The requested name for a single input, or null to use its native name.</param>
    /// <param name="visibilityEntry">The exact preview row whose visibility overrides apply.</param>
    /// <param name="visibilityOverrides">The caller's captured visibility choices.</param>
    /// <param name="includeLevelObjects">Whether to include supported companion placements.</param>
    /// <param name="includeCollisionOverlay">Whether to include the existing supported collision overlays.</param>
    /// <returns>Completion after processing and current-source row reconciliation, including cancellation.</returns>
    public async Task ConvertAsync(
        IReadOnlyList<MeshFileEntry> entries,
        string outputDir,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        MeshOutputFormat outputFormat,
        string? singleOutputStem = null,
        MeshFileEntry? visibilityEntry = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false)
    {
        var inputFailure = captureInputFailure();
        entries = entries.ToArray();
        var diagnosticNames = entries.Select(static entry =>
            string.IsNullOrWhiteSpace(entry.RelativePath) ? entry.FileName : entry.RelativePath).ToArray();
        var skeletons = CaptureSkeletonSelections(entries);
        var sources = entries.Select(static entry => entry.SourceLifetime).ToArray();
        var sourceTokens = sources.Select(static source => source?.Snapshot.CancellationToken ?? CancellationToken.None).ToArray();
        var operation = operationCoordinator.BeginResource("Progress.MeshConverting", plannedExportCount: entries.Count);
        MeshConversionBatchOperation? handler = null;
        var exportOutcome = OperationJobOutcome.Faulted;
        Exception? exportFailure = null;
        Exception? propagatedFailure = null;
        try
        {
            operation.TryApply(() =>
            {
                for (var index = 0; index < entries.Count; index++)
                {
                    if (ReferenceEquals(entries[index].SourceLifetime, sources[index]) && !sourceTokens[index].IsCancellationRequested)
                    {
                        entries[index].TriangleCount = 0;
                        entries[index].Status = ExtractionStatus.Pending;
                    }
                }
            });

            var stopwatch = Stopwatch.StartNew();
            var totalFiles = entries.Count;
            var cancelled = false;
            Exception? executionFailure = null;
            var acceptingProgress = 1;
            var token = operation.Token;
            var outputPlan = entries.Count > 1
                ? PlanBatchOutputs(entries, MeshBatchOutputNaming.ConversionStem, includeHandsetSky: true)
                : null;
            handler = new MeshConversionBatchOperation(entries.Count, (entryIndex, cancellationToken, onPublished) =>
            {
                var entry = entries[entryIndex];
                var planned = outputPlan?[entryIndex];
                var entryOutputDir = planned is { } output
                    ? GetPlannedOutputDirectory(outputDir, output.Subdirectory)
                    : outputDir;
                return MeshConverterTabFileConverter.ConvertFile(
                    entry,
                    entryOutputDir,
                    worldzoneTimeOfDay,
                    worldzoneScale,
                    outputFormat,
                    outputStem: planned?.Stem ?? singleOutputStem,
                    visibilityOverrides: ReferenceEquals(entry, visibilityEntry) ? visibilityOverrides : null,
                    includeLevelObjects: includeLevelObjects,
                    xbxSkeletonSelection: skeletons[entry],
                    includeCollisionOverlay: includeCollisionOverlay,
                    cancellationToken: cancellationToken, onPublished: onPublished);
            }, inputFailure);
            var request = new SequentialOperationRequest<int, MeshConversionItemResult>(
                Enumerable.Range(0, entries.Count),
                starting: (_, index) => dispatcher.TryEnqueue(() => operation.TryApply(() =>
                {
                    if (Volatile.Read(ref acceptingProgress) != 0 &&
                        ReferenceEquals(entries[index].SourceLifetime, sources[index]) && !sourceTokens[index].IsCancellationRequested)
                    {
                        entries[index].Status = ExtractionStatus.Processing;
                    }
                })),
                completed: item =>
                {
                    var processed = item.Index + 1;
                    operation.Report(processed, totalFiles);
                    dispatcher.TryEnqueue(() => operation.TryApply(() =>
                    {
                        if (Volatile.Read(ref acceptingProgress) != 0 &&
                            ReferenceEquals(entries[item.Index].SourceLifetime, sources[item.Index]) &&
                            !sourceTokens[item.Index].IsCancellationRequested)
                        {
                            operation.SetProgress((double)processed / totalFiles * 100,
                                () => ApplyConversionResult(entries[item.Index], item.Result));
                        }
                    }));
                });

            try
            {
                var batch = new SequentialOperation<int, MeshConversionItemResult>(handler);
                await Task.Run(() => batch.ExecuteAsync(request, token), token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                inputFailure(error);
                cancelled = true;
            }
            catch (Exception ex)
            {
                inputFailure(ex);
                executionFailure = ex;
            }
            finally
            {
                // Queued progress is now obsolete. Publish the recorded outcomes synchronously before
                // Complete invalidates this generation, including results returned after cancellation.
                Volatile.Write(ref acceptingProgress, 0);
                for (var index = 0; index < entries.Count; index++)
                {
                    try
                    {
                        operation.TryApply(() =>
                        {
                            if (ReferenceEquals(entries[index].SourceLifetime, sources[index]) && !sourceTokens[index].IsCancellationRequested)
                            {
                                ApplyConversionResult(entries[index], handler.Results[index]?.Result);
                            }
                        });
                    }
                    catch (Exception error)
                    {
                        inputFailure(error);
                        executionFailure = executionFailure is null ? error : new AggregateException(executionFailure, error);
                    }
                }
            }

            // A later writer failure does not revoke earlier normally returned publications.
            var retainedOutputs = handler.Results
                .OfType<SequentialOperationItemResult<int, MeshConversionItemResult>>()
                .Where(static item => item.Result.Error is not null)
                .SelectMany(static item => item.Result.OutputPaths)
                .Select(path => Path.GetRelativePath(outputDir, path)).ToArray();
            if (executionFailure is not null)
            {
                exportFailure = executionFailure;
                if (retainedOutputs.Length == 0)
                {
                    operation.SetStatusResource("Status.MeshConversionFailed", executionFailure.Message);
                }
                else
                {
                    operation.SetStatusResource("Status.MeshConversionFailedWithOutputs",
                        executionFailure.Message, retainedOutputs.Length, string.Join(Environment.NewLine, retainedOutputs));
                }
            }
            else if (cancelled || token.IsCancellationRequested)
            {
                exportOutcome = OperationJobOutcome.Canceled;
                SetConversionCanceledStatus(operation, retainedOutputs);
            }
            else
            {
                stopwatch.Stop();
                operation.SetProgress(100);

                var completed = handler.Results.OfType<SequentialOperationItemResult<int, MeshConversionItemResult>>().ToArray();
                var successful = completed.Where(static item => item.Result.Error is null).ToArray();
                var totalTriangles = successful.Aggregate(0, static (sum, item) => unchecked(sum + item.Result.Triangles));
                var firstError = completed.FirstOrDefault(static item => item.Result.Error is not null)?.Result.Error?.Message;

                var statusKey = "Status.MeshConversionCompleted";
                if (firstError is not null)
                {
                    statusKey = retainedOutputs.Length == 0 ? "Status.MeshConversionCompletedWithError"
                        : "Status.MeshConversionCompletedWithErrorAndOutputs";
                }

                exportOutcome = OperationJobOutcome.Completed;
                if (!operation.TrySetSuccessStatusResource(statusKey, successful.Length, totalFiles,
                        totalTriangles, stopwatch.Elapsed.TotalSeconds, firstError,
                        retainedOutputs.Length, string.Join(Environment.NewLine, retainedOutputs)))
                {
                    exportOutcome = OperationJobOutcome.Canceled;
                    SetConversionCanceledStatus(operation, retainedOutputs);
                }
            }
        }
        catch (Exception error)
        {
            inputFailure(error);
            exportFailure = propagatedFailure = error;
        }
        finally
        {
            // Recorded output wins over delayed or rejected progress observers; worker results are already drained.
            var confirmed = 0;
            var written = 0;
            if (handler is not null)
            {
                foreach (var item in handler.Results)
                {
                    if (item is null) { continue; }
                    confirmed++;
                    if (item.Result.Error is null) { written++; }
                }
                try
                {
                    operation.ReportDiagnostics(handler.Results.Select((item, index) =>
                        (index, diagnosticNames[index], item?.Result.Warnings ?? Array.Empty<string>())));
                }
                catch (Exception presentationFailure)
                {
                    operation.RecordPresentationFailure(presentationFailure);
                }
            }
            try { operation.Complete(confirmed, written, exportOutcome, exportFailure?.Message); }
            catch (Exception presentationFailure)
            {
                propagatedFailure = exportFailure is null ? presentationFailure
                    : new AggregateException("Mesh conversion and presentation failed.", exportFailure, presentationFailure);
            }
        }
        if (propagatedFailure is not null)
        {
            // Cleanup has finished; preserve the original failure type and stack without throwing from finally.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(propagatedFailure);
        }
    }

    /// <summary>Reports cancellation while retaining the exact relative paths confirmed before a later writer stopped.</summary>
    /// <param name="operation">The original window operation and its live localized status authority.</param>
    /// <param name="outputs">Confirmed paths from incomplete items; no model or source payload is retained.</param>
    private static void SetConversionCanceledStatus(MeshConverterTabOperationCoordinator.Operation operation,
        string[] outputs)
    {
        if (outputs.Length == 0)
        {
            operation.SetStatusResource("Status.MeshConversionCanceled");
        }
        else
        {
            operation.SetStatusResource("Status.MeshConversionCanceledWithOutputs",
                outputs.Length, string.Join(Environment.NewLine, outputs));
        }
    }

    /// <summary>Publishes one confirmed outcome, or restores an interrupted or unstarted row to pending.</summary>
    /// <param name="entry">The exact original row after source and operation authority are checked.</param>
    /// <param name="result">The retained conversion result; null means no terminal converter result was produced.</param>
    private static void ApplyConversionResult(MeshFileEntry entry, MeshConversionItemResult? result)
    {
        entry.TriangleCount = result?.Triangles ?? 0;
        entry.Status = result switch
        {
            null => ExtractionStatus.Pending,
            { Error: null } => ExtractionStatus.Done,
            _ => ExtractionStatus.Error
        };
    }

    /// <summary>
    ///     Renders each checked entry to PNG(s). With one entry checked and a
    ///     preview loaded, the caller passes the preview GLB directly instead.
    /// </summary>
    public async Task RenderPngBatchAsync(
        IReadOnlyList<MeshFileEntry> entries,
        string outputDir,
        int size,
        float? azimuth,
        float elevation,
        bool objectReview,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        MeshFileEntry? visibilityEntry = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false,
        MeshPendingNativeCapture? selectedActor = null)
    {
        await RenderBatchAsync(entries, outputDir, size, azimuth, elevation, objectReview, null,
            worldzoneTimeOfDay, worldzoneScale, visibilityEntry, visibilityOverrides,
            includeLevelObjects, includeCollisionOverlay, selectedActor);
    }

    /// <summary>Renders one already-built GLB (the loaded preview) to PNG(s).</summary>
    /// <param name="glbBytes">The original preview bytes, borrowed without rebuilding or copying the model.</param>
    /// <param name="outputDir">The selected output directory.</param>
    /// <param name="stem">The original requested output stem.</param>
    /// <param name="size">The selected image size.</param>
    /// <param name="azimuth">The selected single-view azimuth.</param>
    /// <param name="elevation">The selected single-view elevation.</param>
    /// <param name="objectReview">Whether to render the existing ordered object-review presets.</param>
    /// <returns>Completion after rendering, confirmed-output reporting and operation retirement.</returns>
    public async Task RenderPngSingleAsync(
        byte[] glbBytes,
        string outputDir,
        string stem,
        int size,
        float? azimuth,
        float elevation,
        bool objectReview)
    {
        await RenderSingleAsync("Progress.MeshRenderingPng", "Status.MeshRenderFailed", "Status.MeshRenderCanceled",
            "Status.MeshPng", (token, onPublished) =>
                RenderGlbToPngs(glbBytes, outputDir, stem, size, azimuth ?? -90f, elevation, objectReview, onPublished, token),
            (operation, result) => TrySetPngSuccessStatus(operation, result, outputDir));
    }

    /// <summary>Publishes stills or the authored idle from the original displayed model.</summary>
    /// <param name="source">The transferred pre-picker document and original source root, retired even if work never starts.</param>
    /// <param name="outputDir">The selected destination for the original single or object-review view set.</param>
    /// <param name="stem">The captured, collision-planned output stem.</param>
    /// <param name="size">The existing 16 to 4096 pixel long edge.</param>
    /// <param name="azimuth">The captured single-view azimuth in degrees.</param>
    /// <param name="elevation">The captured single-view elevation in degrees.</param>
    /// <param name="objectReview">Whether to use the original ordered five-view preset.</param>
    /// <param name="gifFps">The requested GIF frame rate, or null for PNG.</param>
    /// <returns>Completion after confirmed-output reporting and ordered native/source retirement.</returns>
    public Task RenderNativeAsync(MeshNativePngCaptureSource source, string outputDir, string stem,
        int size, float? azimuth, float elevation, bool objectReview, int? gifFps = null) =>
        MeshPendingNativeCapture.RunAsync(source, async pending =>
    {
        if (gifFps is { } fps)
        {
            var outputPath = Path.Combine(outputDir, stem + ".gif");
            (int Frames, double Duration) rendered = default;
            await RenderSingleAsync("Progress.MeshRenderingGif", "Status.MeshGifRenderFailed",
                "Status.MeshGifRenderCanceled", "Status.MeshGif", async (token, published) =>
                {
                    rendered = await MeshNativeGifRenderer.RenderOwnedAsync(pending.Take(), outputPath, size,
                        fps, azimuth, elevation, published, token).ConfigureAwait(false);
                }, (operation, _) => operation.TrySetSuccessStatusResource("Status.MeshGifRendered",
                    rendered.Frames, rendered.Duration, Path.GetFileName(outputPath)));
            return;
        }
        await RenderSingleAsync("Progress.MeshRenderingPng", "Status.MeshRenderFailed", "Status.MeshRenderCanceled",
            "Status.MeshPng", (token, published) => MeshNativePngRenderer.RenderOwnedAsync(pending.Take(),
                outputDir, stem, size, azimuth, elevation, objectReview, published, nativeCamera: null,
                cancellationToken: token),
            (operation, result) => TrySetPngSuccessStatus(operation, result, outputDir));
    });

    /// <summary>
    ///     Converts and renders one entry. This is used when a worldzone must be
    ///     rebuilt with export-only lighting/scale settings or when no preview
    ///     GLB has been loaded yet.
    /// </summary>
    /// <param name="entry">The original selected source entry; its skeleton choice is captured before yielding.</param>
    /// <param name="outputDir">The selected output directory.</param>
    /// <param name="stem">The original requested output stem.</param>
    /// <param name="size">The selected image size.</param>
    /// <param name="azimuth">The selected single-view azimuth.</param>
    /// <param name="elevation">The selected single-view elevation.</param>
    /// <param name="objectReview">Whether to render the existing ordered object-review presets.</param>
    /// <param name="worldzoneTimeOfDay">The existing world variant used when rebuilding the entry.</param>
    /// <param name="worldzoneScale">The existing world coordinate scale.</param>
    /// <param name="visibilityOverrides">The captured visibility choices passed to the original converter.</param>
    /// <param name="includeLevelObjects">Whether to include supported companion placements.</param>
    /// <param name="includeCollisionOverlay">Whether to include the existing collision overlay.</param>
    /// <returns>Completion after conversion, rendering and confirmed-output reporting drain.</returns>
    public async Task RenderPngEntryAsync(
        MeshFileEntry entry,
        string outputDir,
        string stem,
        int size,
        float? azimuth,
        float elevation,
        bool objectReview,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false)
    {
        var skeletonSelection = entry.XbxSkeletonSelection;
        await RenderSingleAsync("Progress.MeshRenderingPng", "Status.MeshRenderFailed", "Status.MeshRenderCanceled",
            "Status.MeshPng", async (token, onPublished) =>
            {
                if (!await RenderEntryPngAsync(entry, outputDir, stem, size, azimuth, elevation, objectReview,
                    worldzoneTimeOfDay, worldzoneScale, visibilityOverrides, includeLevelObjects,
                    skeletonSelection, includeCollisionOverlay, null, onPublished, token).ConfigureAwait(false))
                    throw new InvalidOperationException("The selected mesh produced no geometry.");
            }, (operation, result) => TrySetPngSuccessStatus(operation, result, outputDir));
    }

    private static async Task<bool> RenderEntryPngAsync(MeshFileEntry entry, string directory, string stem, int size,
        float? azimuth, float elevation, bool objectReview, WorldzoneTimeOfDay timeOfDay, float worldScale,
        IReadOnlyDictionary<string, bool>? visibility, bool includeLevelObjects, XbxSkeletonSelection? skeleton,
        bool includeCollision, MeshPendingNativeCapture? selectedActor, Action<string> onPublished, CancellationToken token)
    {
        if (entry.IsJ2meRider)
        {
            var rider = J2meRiderRows.Open(entry, token);
            var image = rider.RenderDefault(token);
            var path = Path.Combine(directory, stem + ".png");
            rider.SavePng(path, image, token);
            onPublished(path);
            return true;
        }
        if (entry.IsArtworkOnlySkater)
        {
            var image = SkaterSelectArtwork.Read(entry, null, token);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, stem + ".png");
            await PngExporter.SavePngAsync(image, path, cancellationToken: token).ConfigureAwait(false);
            onPublished(path);
            return true;
        }
        MeshNativePngCaptureSource native;
        if (selectedActor is not null)
        {
            Directory.CreateDirectory(directory);
            native = selectedActor.Take();
        }
        else if (entry.IsPakWorldzone && (includeLevelObjects || !entry.HasSupportedLevelObjectCompanion) &&
                 (!includeCollision || !entry.HasSupportedCollisionOverlayCompanion))
        {
            // The admitted export lease owns this exact PAK or archive occurrence through the render.
            var source = entry.Source;
            var protectedInput = source.FileSystemPath ?? (source as ArchiveAssetSource)?.Backend.ArchivePath;
            var scene = new Ps2WorldzoneNativeSource(source).Prepare(timeOfDay, worldScale, visibility, token: token);
            ThawWorldzonePngCapture.Write(scene, directory, stem, [protectedInput], size, azimuth, elevation,
                objectReview, onPublished, token);
            return true;
        }
        else
        {
            var nativeCourse = entry.IsDownhillJamCourse || entry.DhjLevel is not null;
            var requiresNative = entry.NamedSkaterId is not null || nativeCourse;
            var result = MeshConverterTabFileConverter.PreparePreview(entry, timeOfDay, worldScale, visibility,
                includeLevelObjects, skeleton, includeCollision, encodeCompatibility: !requiresNative,
                gbaInspectionLight: MeshPreviewLighting.SkaterKey, cancellationToken: token, skaterPngOnly: !nativeCourse,
                preferNativePs2Level: entry.IsRwBsp);
            if (result.Ps2Level?.Scene.RenderWare is { } foundry)
            {
                var source = entry.Source;
                var protectedInput = source.FileSystemPath ?? (source as ArchiveAssetSource)?.Backend.ArchivePath;
                RwBspPngCapture.Write(foundry, directory, stem, [protectedInput], size, azimuth, elevation,
                    objectReview, onPublished, token);
                return true;
            }

            if (result.SharedScene is null && !requiresNative)
            {
                if (result.GlbBytes is not { Length: > 0 } bytes) return false;
                Directory.CreateDirectory(directory);
                RenderGlbToPngs(bytes, directory, stem, size, azimuth ?? -90f, elevation, objectReview, onPublished, token);
                return true;
            }
            Directory.CreateDirectory(directory);
            native = await MeshNativeRenderService.PrepareCheckedEntryAsync(entry, result, size, azimuth, elevation,
                objectReview, token).ConfigureAwait(false);
        }
        await MeshNativePngRenderer.RenderOwnedAsync(native, directory, stem, size, azimuth, elevation, objectReview,
            onPublished, nativeCamera: null, cancellationToken: token).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    ///     Renders named skaters with the native scene and other checked animated models with the GLB renderer.
    /// </summary>
    public async Task RenderGifBatchAsync(
        IReadOnlyList<MeshFileEntry> entries,
        string outputDir,
        int size,
        int fps,
        float? azimuth,
        float elevation,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        MeshFileEntry? visibilityEntry = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false,
        MeshPendingNativeCapture? selectedActor = null)
    {
        await RenderBatchAsync(entries, outputDir, size, azimuth, elevation, false, fps,
            worldzoneTimeOfDay, worldzoneScale, visibilityEntry, visibilityOverrides,
            includeLevelObjects, includeCollisionOverlay, selectedActor: selectedActor);
    }

    /// <summary>Sequences both artwork batches and reconciles confirmed outputs before terminal display retirement.</summary>
    /// <param name="entries">Original checked occurrences, copied before any asynchronous work.</param>
    /// <param name="outputDir">The captured destination and existing collision-planner root.</param>
    /// <param name="size">The unchanged render size.</param>
    /// <param name="azimuth">The captured camera azimuth.</param>
    /// <param name="elevation">The captured camera elevation.</param>
    /// <param name="objectReview">Whether PNG uses the existing ordered object-review views.</param>
    /// <param name="gifFramesPerSecond">The GIF frame rate, or null for the PNG route.</param>
    /// <param name="worldzoneTimeOfDay">The existing world variant selection.</param>
    /// <param name="worldzoneScale">The existing world coordinate scale.</param>
    /// <param name="visibilityEntry">The exact preview occurrence whose visibility overrides apply.</param>
    /// <param name="visibilityOverrides">The existing captured visibility choices.</param>
    /// <param name="includeLevelObjects">Whether supported companion placements are included.</param>
    /// <param name="includeCollisionOverlay">Whether existing collision overlays are included.</param>
    /// <param name="selectedActor">The selected skater's retained scene and acknowledged pose.</param>
    /// <returns>Completion after the worker and terminal result presentation drain.</returns>
    /// <remarks>The admitted outer workflow retains sources and failed-input cleanup. Individual renderer calls
    /// remain synchronous and noncancelable; Shared checks cancellation at the existing input boundaries.</remarks>
    private async Task RenderBatchAsync(IReadOnlyList<MeshFileEntry> entries, string outputDir, int size,
        float? azimuth, float elevation, bool objectReview, int? gifFramesPerSecond,
        WorldzoneTimeOfDay worldzoneTimeOfDay, float worldzoneScale, MeshFileEntry? visibilityEntry,
        IReadOnlyDictionary<string, bool>? visibilityOverrides, bool includeLevelObjects, bool includeCollisionOverlay,
        MeshPendingNativeCapture? selectedActor = null)
    {
        var inputFailure = captureInputFailure();
        entries = entries.ToArray();
        var skeletons = CaptureSkeletonSelections(entries);
        var statusPrefix = gifFramesPerSecond.HasValue ? "Status.MeshGif" : "Status.MeshPng";
        var progressKey = gifFramesPerSecond.HasValue ? "Progress.MeshRenderingGifs" : "Progress.MeshRenderingPngs";
        var operation = operationCoordinator.BeginResource(progressKey, plannedExportCount: entries.Count);
        MeshRenderBatchOperation? handler = null;
        var outcome = OperationJobOutcome.Faulted;
        Exception? executionFailure = null;
        Exception? propagatedFailure = null;
        Exception? terminalPresentationFailure = null;
        try
        {
            var token = operation.Token;
            var outputPlan = entries.Count > 1 ? PlanBatchOutputs(entries, MeshBatchOutputNaming.RenderStem) : null;
            handler = MeshRenderBatchOperation.CreateAsync(entries.Count, async (entryIndex, cancellationToken, onPublished) =>
            {
                var entry = entries[entryIndex];
                var planned = outputPlan?[entryIndex];
                var stem = planned?.Stem ?? MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
                var captured = ReferenceEquals(entry, visibilityEntry) ? selectedActor : null;
                if (gifFramesPerSecond is not { } fps)
                {
                    await RenderEntryPngAsync(entry, Path.Combine(outputDir, planned?.Subdirectory ?? ""), stem,
                        size, azimuth, elevation, objectReview, worldzoneTimeOfDay, worldzoneScale,
                        ReferenceEquals(entry, visibilityEntry) ? visibilityOverrides : null, includeLevelObjects,
                        skeletons[entry], includeCollisionOverlay, captured, onPublished, cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (entry.NamedSkaterId is not null)
                {
                    var directory = GetPlannedOutputDirectory(outputDir, planned?.Subdirectory ?? "");
                    var actor = captured?.Take() ?? await MeshNativeRenderService.PrepareCheckedEntryAsync(entry,
                        MeshConverterTabFileConverter.PreparePreview(entry, encodeCompatibility: false,
                            cancellationToken: cancellationToken), size, azimuth, elevation, false, cancellationToken).ConfigureAwait(false);
                    await MeshNativeGifRenderer.RenderOwnedAsync(actor, Path.Combine(directory, stem + ".gif"), size,
                        fps, azimuth, elevation, onPublished, cancellationToken).ConfigureAwait(false);
                    return;
                }
                var visibility = ReferenceEquals(entry, visibilityEntry) ? visibilityOverrides : null;
                var (glb, _) = MeshConverterTabFileConverter.ConvertToGlbBytes(entry, worldzoneTimeOfDay,
                    worldzoneScale, visibility,
                    includeLevelObjects, skeletons[entry], includeCollisionOverlay, cancellationToken);
                if (glb is null || glb.Length == 0 || !GlbHasAnimations(glb))
                {
                    glb = PreparePsxGifAnimation(entry, visibility, cancellationToken);
                    if (glb is null)
                    {
                        return;
                    }
                }
                var entryOutputDir = planned is { } output
                    ? GetPlannedOutputDirectory(outputDir, output.Subdirectory)
                    : outputDir;
                var outputPath = Path.Combine(entryOutputDir, stem + ".gif");
                var rendered = RenderGlbToGif(glb, outputPath, size, fps, azimuth ?? -90f, elevation);
                // Zero-duration animations return without writing, even when an older file already exists.
                if (rendered.Frames > 0) onPublished(outputPath);
            }, inputFailure);
            var request = new SequentialOperationRequest<int, MeshRenderItemResult>(Enumerable.Range(0, entries.Count),
                completed: item =>
                {
                    // The existing counted native display coalesces worker reports and fences late updates.
                    operation.Report(item.Index + 1, entries.Count);
                });
            var canceled = false;
            try
            {
                var batch = new SequentialOperation<int, MeshRenderItemResult>(handler);
                await Task.Run(() => batch.ExecuteAsync(request, token), token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                inputFailure(error);
                canceled = true;
            }
            catch (Exception error)
            {
                inputFailure(error);
                executionFailure = error;
            }
            var completed = handler.Results.OfType<SequentialOperationItemResult<int, MeshRenderItemResult>>().ToArray();
            var allOutputs = completed.SelectMany(item => item.Result.OutputPaths)
                .Select(path => Path.GetRelativePath(outputDir, path)).ToArray();
            if (executionFailure is not null)
            {
                if (allOutputs.Length == 0)
                {
                    operation.SetStatusResource(statusPrefix + "RenderFailed", executionFailure.Message);
                }
                else
                {
                    operation.SetStatusResource(statusPrefix + "RenderFailedWithOutputs", executionFailure.Message,
                        allOutputs.Length, string.Join(Environment.NewLine, allOutputs));
                }
            }
            else if (canceled || token.IsCancellationRequested)
            {
                outcome = OperationJobOutcome.Canceled;
                SetRenderCanceledStatus(operation, statusPrefix, allOutputs);
            }
            else
            {
                var rendered = completed.Count(item => item.Result.Succeeded);
                var skipped = completed.Length - rendered;
                var firstFailure = completed.FirstOrDefault(item => item.Result.Error is not null);
                var firstError = firstFailure is null ? null
                    : $"{entries[firstFailure.Input].FileName}: {firstFailure.Result.Error!.Message}";
                var partialOutputs = completed.Where(item => item.Result.Error is not null)
                    .SelectMany(item => item.Result.OutputPaths)
                    .Select(path => Path.GetRelativePath(outputDir, path)).ToArray();
                var suffix = (skipped > 0, firstError is not null) switch
                {
                    (true, true) => "BatchCompletedWithSkippedAndError",
                    (true, false) => "BatchCompletedWithSkipped",
                    (false, true) => "BatchCompletedWithError",
                    _ => "BatchCompleted"
                };
                if (partialOutputs.Length > 0)
                {
                    suffix = "BatchCompletedWithPartialOutputs";
                }
                outcome = OperationJobOutcome.Completed;
                if (!operation.TrySetSuccessStatusResource(statusPrefix + suffix, rendered, outputDir, skipped,
                    firstError, partialOutputs.Length, string.Join(Environment.NewLine, partialOutputs)))
                {
                    outcome = OperationJobOutcome.Canceled;
                    SetRenderCanceledStatus(operation, statusPrefix, allOutputs);
                }
            }
        }
        catch (Exception error)
        {
            outcome = OperationJobOutcome.Faulted;
            executionFailure ??= error;
            propagatedFailure = error;
        }
        finally
        {
            var confirmed = 0;
            var written = 0;
            if (handler is not null)
            {
                foreach (var item in handler.Results)
                {
                    if (item is null) { continue; }
                    confirmed++;
                    if (item.Result.Succeeded) { written++; }
                }
            }
            try { operation.Complete(confirmed, written, outcome, executionFailure?.Message); }
            catch (Exception presentationFailure)
            {
                terminalPresentationFailure = presentationFailure;
            }
        }
        var unhandledFailure = MeshRenderBatchOperation.GetUnhandledFailure(
            executionFailure, propagatedFailure, terminalPresentationFailure);
        if (unhandledFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(unhandledFailure);
        }
    }

    /// <summary>Reports every normally returned output retained by a canceled batch, including incomplete view sets.</summary>
    /// <param name="operation">The existing presentation authority after worker drain.</param>
    /// <param name="statusPrefix">The existing PNG or GIF resource-key prefix.</param>
    /// <param name="outputs">Confirmed relative paths from all admitted occurrences in publication order.</param>
    private static void SetRenderCanceledStatus(MeshConverterTabOperationCoordinator.Operation operation,
        string statusPrefix, string[] outputs)
    {
        if (outputs.Length == 0)
        {
            operation.SetStatusResource(statusPrefix + "RenderCanceled");
        }
        else
        {
            operation.SetStatusResource(statusPrefix + "RenderCanceledWithOutputs", outputs.Length,
                string.Join(Environment.NewLine, outputs));
        }
    }

    /// <summary>Renders one already-built GLB (the loaded preview) to a GIF.</summary>
    /// <param name="glbBytes">The original preview bytes, borrowed without rebuilding or copying the model.</param>
    /// <param name="outputPath">The original selected GIF path.</param>
    /// <param name="size">The selected image size.</param>
    /// <param name="fps">The selected animation frame rate.</param>
    /// <param name="azimuth">The selected camera azimuth.</param>
    /// <param name="elevation">The selected camera elevation.</param>
    /// <returns>Completion after the encoder returns and its confirmed output or explicit skip is reported.</returns>
    /// <remarks>Cancellation prevents encoder admission; an already running synchronous encode finishes before retirement.</remarks>
    public async Task RenderGifSingleAsync(
        byte[] glbBytes,
        string outputPath,
        int size,
        int fps,
        float azimuth,
        float elevation)
    {
        (int Frames, double Duration) rendered = default;
        await RenderSingleAsync("Progress.MeshRenderingGif", "Status.MeshGifRenderFailed", "Status.MeshGifRenderCanceled",
            "Status.MeshGif", (token, onPublished) =>
            {
                token.ThrowIfCancellationRequested();
                rendered = RenderGlbToGif(glbBytes, outputPath, size, fps, azimuth, elevation);
                if (rendered.Frames > 0)
                {
                    onPublished(outputPath);
                }
            }, (operation, result) => result.OutputPaths.Count == 0
                ? operation.TrySetSuccessStatusResource("Status.MeshGifRenderSkipped")
                : operation.TrySetSuccessStatusResource("Status.MeshGifRendered",
                    rendered.Frames, rendered.Duration, Path.GetFileName(outputPath)));
    }

    /// <summary>Runs a single original render through Shared sequencing and retains its confirmed files before presentation.</summary>
    /// <param name="progressKey">The original localized progress label.</param>
    /// <param name="failureKey">The original ordinary-error caption when no output was confirmed.</param>
    /// <param name="canceledKey">The original cancellation caption when no output was confirmed.</param>
    /// <param name="partialStatusPrefix">The existing PNG or GIF prefix for localized retained-output captions.</param>
    /// <param name="render">The original preview or rebuild route, with immediate synchronous publication receipts.</param>
    /// <param name="publishSuccess">Reports the original successful caption, or the explicit zero-frame GIF skip.</param>
    /// <returns>Completion after processing, result publication and the existing operation lease drain.</returns>
    /// <remarks>Source leases remain with the admitted outer workflow. Native counts describe one input occurrence,
    /// while partial file paths are reported separately. Cancellation stops the next PNG view or GIF admission;
    /// an in-progress synchronous draw or encode finishes before its output is recorded.</remarks>
    private Task RenderSingleAsync(string progressKey, string failureKey, string canceledKey,
        string partialStatusPrefix, Action<CancellationToken, Action<string>> render,
        Func<MeshConverterTabOperationCoordinator.Operation, MeshRenderItemResult, bool> publishSuccess)
        => RenderSingleAsync(progressKey, failureKey, canceledKey, partialStatusPrefix,
            (token, onPublished) =>
            {
                render(token, onPublished);
                return Task.CompletedTask;
            }, publishSuccess);

    /// <summary>Awaits the original render operation's asynchronous adapter before reporting retained outputs.</summary>
    /// <param name="progressKey">The existing localized progress caption.</param>
    /// <param name="failureKey">The existing ordinary-error caption.</param>
    /// <param name="canceledKey">The existing no-output cancellation caption.</param>
    /// <param name="partialStatusPrefix">The existing PNG or GIF partial-output resource prefix.</param>
    /// <param name="render">Drains rendering, writes and input retirement before completing.</param>
    /// <param name="publishSuccess">Publishes the original successful output caption.</param>
    /// <returns>Completion after asynchronous processing and the existing terminal presentation retire.</returns>
    private async Task RenderSingleAsync(string progressKey, string failureKey, string canceledKey,
        string partialStatusPrefix, Func<CancellationToken, Action<string>, Task> render,
        Func<MeshConverterTabOperationCoordinator.Operation, MeshRenderItemResult, bool> publishSuccess)
    {
        var inputFailure = captureInputFailure();
        var operation = operationCoordinator.BeginResource(progressKey, plannedExportCount: 1);
        MeshRenderBatchOperation? handler = null;
        var outcome = OperationJobOutcome.Faulted;
        Exception? executionFailure = null;
        Exception? propagatedFailure = null;
        Exception? terminalPresentationFailure = null;
        try
        {
            var token = operation.Token;
            handler = MeshRenderBatchOperation.CreateAsync(1, (_, cancellationToken, onPublished) =>
                render(cancellationToken, onPublished), inputFailure);
            var request = new SequentialOperationRequest<int, MeshRenderItemResult>(Enumerable.Range(0, 1),
                completed: _ => operation.Report(1, 1));
            try
            {
                var batch = new SequentialOperation<int, MeshRenderItemResult>(handler);
                await Task.Run(() => batch.ExecuteAsync(request, token), token);
            }
            catch (Exception error)
            {
                // Record the primary before the existing input-retirement observer can itself fail.
                executionFailure = error;
                inputFailure(error);
            }

            var result = handler.Results[0]?.Result;
            executionFailure ??= result?.Error;
            if (executionFailure is not null && executionFailure is not OperationCanceledException)
            {
                if (result is { OutputPaths.Count: > 0 })
                {
                    operation.SetStatusResource(partialStatusPrefix + "RenderFailedWithOutputs", executionFailure.Message,
                        result.OutputPaths.Count, string.Join(Environment.NewLine, result.OutputPaths));
                }
                else
                {
                    operation.SetStatusResource(failureKey, executionFailure.Message);
                }
            }
            else if (executionFailure is OperationCanceledException || token.IsCancellationRequested)
            {
                // Single-render routes historically present any original OperationCanceledException as canceled.
                outcome = OperationJobOutcome.Canceled;
                SetSingleRenderCanceledStatus(operation, canceledKey, partialStatusPrefix, result);
            }
            else
            {
                outcome = OperationJobOutcome.Completed;
                if (!publishSuccess(operation, result!))
                {
                    outcome = OperationJobOutcome.Canceled;
                    SetSingleRenderCanceledStatus(operation, canceledKey, partialStatusPrefix, result);
                }
            }
        }
        catch (Exception error)
        {
            outcome = OperationJobOutcome.Faulted;
            executionFailure ??= error;
            propagatedFailure = error;
        }
        finally
        {
            var result = handler?.Results[0]?.Result;
            try
            {
                operation.Complete(result is null ? 0 : 1, result?.Succeeded == true ? 1 : 0,
                    outcome, executionFailure?.Message);
            }
            catch (Exception presentationFailure)
            {
                terminalPresentationFailure = presentationFailure;
            }
        }
        var unhandledFailure = MeshRenderBatchOperation.GetUnhandledFailure(
            executionFailure, propagatedFailure, terminalPresentationFailure);
        if (unhandledFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(unhandledFailure);
        }
    }

    /// <summary>Preserves the original PNG success captions after all requested views return normally.</summary>
    /// <param name="operation">The existing operation's guarded terminal presentation authority.</param>
    /// <param name="result">The drained receipt containing every completed view in original order.</param>
    /// <param name="outputDir">The original destination displayed for multiple views.</param>
    /// <returns>Whether the original operation still owns uncanceled success publication.</returns>
    private static bool TrySetPngSuccessStatus(MeshConverterTabOperationCoordinator.Operation operation,
        MeshRenderItemResult result, string outputDir) => result.OutputPaths.Count == 1
        ? operation.TrySetSuccessStatusResource("Status.MeshPngRendered", Path.GetFileName(result.OutputPaths[0]))
        : operation.TrySetSuccessStatusResource("Status.MeshPngViewsRendered", result.OutputPaths.Count, outputDir);

    /// <summary>Reports confirmed files even when cancellation interrupts a view set or follows the last write.</summary>
    /// <param name="operation">The existing operation's terminal presentation authority.</param>
    /// <param name="canceledKey">The original caption used when no output was confirmed.</param>
    /// <param name="partialStatusPrefix">The existing PNG or GIF retained-output caption prefix.</param>
    /// <param name="result">The drained receipt, or null when cancellation prevented any confirmed result.</param>
    private static void SetSingleRenderCanceledStatus(MeshConverterTabOperationCoordinator.Operation operation,
        string canceledKey, string partialStatusPrefix, MeshRenderItemResult? result)
    {
        if (result is { OutputPaths.Count: > 0 })
        {
            operation.SetStatusResource(partialStatusPrefix + "RenderCanceledWithOutputs", result.OutputPaths.Count,
                string.Join(Environment.NewLine, result.OutputPaths));
        }
        else
        {
            operation.SetStatusResource(canceledKey);
        }
    }

    /// <summary>Renders the original ordered PNG view set and reports each complete write before starting another.</summary>
    /// <param name="glbBytes">The existing prepared model bytes.</param>
    /// <param name="outputDir">The unchanged render destination.</param>
    /// <param name="stem">The existing collision-planned output stem.</param>
    /// <param name="size">The existing render size.</param>
    /// <param name="azimuth">The selected single-view azimuth.</param>
    /// <param name="elevation">The selected single-view elevation.</param>
    /// <param name="objectReview">Whether to use the original ordered object-review presets.</param>
    /// <param name="onPublished">Optional synchronous receipt invoked only after a complete PNG writer return.</param>
    /// <param name="cancellationToken">Stops preparation or the next view; an in-progress raster draw finishes normally.</param>
    private static void RenderGlbToPngs(
        byte[] glbBytes,
        string outputDir,
        string stem,
        int size,
        float azimuth,
        float elevation,
        bool objectReview,
        Action<string>? onPublished = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tempGlb = GlbScratchFile.Write(glbBytes, "MeshRender");
        try
        {
            IReadOnlyList<RenderView> views = objectReview
                ? GlbRenderPresets.ObjectReview
                : [new RenderView("", azimuth, elevation)];

            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var suffix = view.Name.Length > 0 ? "_" + view.Name : "";
                var pngPath = Path.Combine(outputDir, stem + suffix + ".png");
                GlbRenderer.RenderToFile(tempGlb, pngPath, size, view.Azimuth, view.Elevation);
                onPublished?.Invoke(pngPath);
            }
        }
        finally
        {
            GlbScratchFile.TryDelete(tempGlb);
        }
    }

    private static IReadOnlyList<MeshOutputPathPlanner.PlannedOutput> PlanBatchOutputs(
        IReadOnlyList<MeshFileEntry> entries,
        Func<string, string> stemOf,
        bool includeHandsetSky = false)
    {
        var files = entries.Select(static entry => entry.FilePath).ToArray();
        HashSet<string> tracks = includeHandsetSky ? entries.Where(entry => entry.DhjLevel is not null)
            .Select(entry => entry.FilePath).ToHashSet(StringComparer.Ordinal) : [];
        return MeshOutputPathPlanner.Plan(files, stemOf,
            (file, stem) => tracks.Contains(file) ? [stem, stem + "_sky"] : [stem], inputRoot: null);
    }

    private static string GetPlannedOutputDirectory(string outputRoot, string subdirectory)
    {
        var directory = subdirectory.Length == 0
            ? outputRoot
            : Path.Combine(outputRoot, subdirectory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static (int Frames, double Duration) RenderGlbToGif(
        byte[] glbBytes,
        string outputPath,
        int size,
        int fps,
        float azimuth,
        float elevation)
    {
        var tempGlb = GlbScratchFile.Write(glbBytes, "MeshRender");
        try
        {
            return GlbGifRenderer.RenderToFile(tempGlb, outputPath, size, fps, azimuth, elevation);
        }
        finally
        {
            GlbScratchFile.TryDelete(tempGlb);
        }
    }

    /// <summary>Uses the character's first matching moving clip when the ordinary GLB has no animation.</summary>
    private static byte[]? PreparePsxGifAnimation(MeshFileEntry entry,
        IReadOnlyDictionary<string, bool>? visibility, CancellationToken token)
    {
        if (entry is not { IsPsx: true, PsxIsSuperModel: true })
        {
            return null;
        }

        var (_, probes) = MeshCharacterClipDiscovery.Discover(entry, null, token);
        var clip = probes.FirstOrDefault(static probe =>
            probe is { Source: PsxAnimationSource, MatchesSkeleton: true, IsSinglePose: false });
        if (clip is null)
        {
            return null;
        }

        var encoded = CharacterAnimationConverter.BuildAnimatedGlb(entry, [clip], visibility,
            cancellationToken: token);
        if (encoded.GlbBytes is not { Length: > 0 } bytes)
        {
            throw new InvalidDataException(encoded.Error ?? "The PSX animation produced no mesh data.");
        }
        return GlbHasAnimations(bytes) ? bytes : null;
    }

    private static bool GlbHasAnimations(byte[] glb)
    {
        try
        {
            if (glb.Length < 20)
            {
                return false;
            }

            var jsonLength = BitConverter.ToInt32(glb, 12);
            if (jsonLength <= 0 || 20 + jsonLength > glb.Length)
            {
                return false;
            }

            var json = Encoding.UTF8.GetString(glb, 20, jsonLength);
            using var doc = JsonDocument.Parse(json.TrimEnd('\0', ' '));
            return doc.RootElement.TryGetProperty("animations", out var anims) &&
                   anims.GetArrayLength() > 0;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<MeshFileEntry, XbxSkeletonSelection?> CaptureSkeletonSelections(
        IReadOnlyList<MeshFileEntry> entries) =>
        entries.ToDictionary(
            static entry => entry,
            static entry => entry.XbxSkeletonSelection);
}
