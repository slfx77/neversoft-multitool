using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Operations;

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
                ? PlanBatchOutputs(entries, MeshBatchOutputNaming.ConversionStem)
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
        float azimuth,
        float elevation,
        bool objectReview,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        MeshFileEntry? visibilityEntry = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false)
    {
        var inputFailure = captureInputFailure();
        var skeletons = CaptureSkeletonSelections(entries);
        var operation = operationCoordinator.BeginResource("Progress.MeshRenderingPngs");
        try
        {
            var token = operation.Token;
            var rendered = 0;
            var skipped = 0;
            string? firstError = null;
            var cancelled = false;
            var outputPlan = entries.Count > 1
                ? PlanBatchOutputs(entries, MeshBatchOutputNaming.RenderStem)
                : null;

            try
            {
                await Task.Run(() =>
                {
                    var processed = 0;
                    for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                    {
                        var entry = entries[entryIndex];
                        if (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }

                        try
                        {
                            var (glb, _) = MeshConverterTabFileConverter.ConvertToGlbBytes(
                                entry,
                                worldzoneTimeOfDay,
                                worldzoneScale,
                                ReferenceEquals(entry, visibilityEntry) ? visibilityOverrides : null,
                                includeLevelObjects,
                                skeletons[entry],
                                includeCollisionOverlay,
                                token);
                            if (glb == null || glb.Length == 0)
                            {
                                skipped++;
                            }
                            else
                            {
                                var planned = outputPlan?[entryIndex];
                                var stem = planned?.Stem
                                           ?? MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
                                var entryOutputDir = planned is { } output
                                    ? GetPlannedOutputDirectory(outputDir, output.Subdirectory)
                                    : outputDir;
                                RenderGlbToPngs(
                                    glb, entryOutputDir, stem, size, azimuth, elevation, objectReview);
                                rendered++;
                            }
                        }
                        catch (OperationCanceledException error) when (token.IsCancellationRequested)
                        {
                            inputFailure(error);
                            cancelled = true;
                            break;
                        }
                        catch (Exception ex)
                        {
                            inputFailure(ex);
                            firstError ??= $"{entry.FileName}: {ex.Message}";
                            skipped++;
                        }

                        processed++;
                        operation.Report(processed, entries.Count);
                        var progress = (double)processed / entries.Count * 100;
                        dispatcher.TryEnqueue(() => operation.SetProgress(progress));
                    }
                }, token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                inputFailure(error);
                cancelled = true;
            }
            catch (Exception ex)
            {
                inputFailure(ex);
                operation.SetStatusResource("Status.MeshPngRenderFailed", ex.Message);
                return;
            }

            if (cancelled || token.IsCancellationRequested)
            {
                operation.SetStatusResource("Status.MeshPngRenderCanceled");
                return;
            }

            var statusKey = (skipped > 0, firstError is not null) switch
            {
                (true, true) => "Status.MeshPngBatchCompletedWithSkippedAndError",
                (true, false) => "Status.MeshPngBatchCompletedWithSkipped",
                (false, true) => "Status.MeshPngBatchCompletedWithError",
                _ => "Status.MeshPngBatchCompleted"
            };

            if (!operation.TrySetSuccessStatusResource(statusKey, rendered, outputDir, skipped, firstError))
            {
                operation.SetStatusResource("Status.MeshPngRenderCanceled");
            }
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>Renders one already-built GLB (the loaded preview) to PNG(s).</summary>
    public async Task RenderPngSingleAsync(
        byte[] glbBytes,
        string outputDir,
        string stem,
        int size,
        float azimuth,
        float elevation,
        bool objectReview)
    {
        var inputFailure = captureInputFailure();
        var operation = operationCoordinator.BeginResource("Progress.MeshRenderingPng", indeterminate: true);
        try
        {
            var outputs = await Task.Run(
                () => RenderGlbToPngs(glbBytes, outputDir, stem, size, azimuth, elevation, objectReview),
                operation.Token);

            var statusPublished = outputs.Count == 1
                ? operation.TrySetSuccessStatusResource("Status.MeshPngRendered", Path.GetFileName(outputs[0]))
                : operation.TrySetSuccessStatusResource("Status.MeshPngViewsRendered", outputs.Count, outputDir);
            if (!statusPublished)
            {
                operation.SetStatusResource("Status.MeshRenderCanceled");
            }
        }
        catch (OperationCanceledException error)
        {
            inputFailure(error);
            operation.SetStatusResource("Status.MeshRenderCanceled");
        }
        catch (Exception ex)
        {
            inputFailure(ex);
            operation.SetStatusResource("Status.MeshRenderFailed", ex.Message);
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>
    ///     Converts and renders one entry. This is used when a worldzone must be
    ///     rebuilt with export-only lighting/scale settings or when no preview
    ///     GLB has been loaded yet.
    /// </summary>
    public async Task RenderPngEntryAsync(
        MeshFileEntry entry,
        string outputDir,
        string stem,
        int size,
        float azimuth,
        float elevation,
        bool objectReview,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false)
    {
        var inputFailure = captureInputFailure();
        var skeletonSelection = entry.XbxSkeletonSelection;
        var operation = operationCoordinator.BeginResource("Progress.MeshRenderingPng", indeterminate: true);
        try
        {
            var outputs = await Task.Run(() =>
            {
                var (glb, _) = MeshConverterTabFileConverter.ConvertToGlbBytes(
                    entry,
                    worldzoneTimeOfDay,
                    worldzoneScale,
                    visibilityOverrides,
                    includeLevelObjects,
                    skeletonSelection,
                    includeCollisionOverlay,
                    operation.Token);
                if (glb == null || glb.Length == 0)
                {
                    throw new InvalidOperationException("The selected mesh produced no geometry.");
                }

                return RenderGlbToPngs(
                    glb, outputDir, stem, size, azimuth, elevation, objectReview);
            }, operation.Token);

            var statusPublished = outputs.Count == 1
                ? operation.TrySetSuccessStatusResource("Status.MeshPngRendered", Path.GetFileName(outputs[0]))
                : operation.TrySetSuccessStatusResource("Status.MeshPngViewsRendered", outputs.Count, outputDir);
            if (!statusPublished)
            {
                operation.SetStatusResource("Status.MeshRenderCanceled");
            }
        }
        catch (OperationCanceledException error)
        {
            inputFailure(error);
            operation.SetStatusResource("Status.MeshRenderCanceled");
        }
        catch (Exception ex)
        {
            inputFailure(ex);
            operation.SetStatusResource("Status.MeshRenderFailed", ex.Message);
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>
    ///     Renders each checked entry to an animated GIF; entries whose GLB has
    ///     no animation clips are skipped (plain meshes convert clip-less).
    /// </summary>
    public async Task RenderGifBatchAsync(
        IReadOnlyList<MeshFileEntry> entries,
        string outputDir,
        int size,
        int fps,
        float azimuth,
        float elevation,
        WorldzoneTimeOfDay worldzoneTimeOfDay,
        float worldzoneScale,
        MeshFileEntry? visibilityEntry = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        bool includeCollisionOverlay = false)
    {
        var inputFailure = captureInputFailure();
        var skeletons = CaptureSkeletonSelections(entries);
        var operation = operationCoordinator.BeginResource("Progress.MeshRenderingGifs");
        try
        {
            var token = operation.Token;
            var rendered = 0;
            var skipped = 0;
            string? firstError = null;
            var cancelled = false;
            var outputPlan = entries.Count > 1
                ? PlanBatchOutputs(entries, MeshBatchOutputNaming.RenderStem)
                : null;

            try
            {
                await Task.Run(() =>
                {
                    var processed = 0;
                    for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                    {
                        var entry = entries[entryIndex];
                        if (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }

                        try
                        {
                            var (glb, _) = MeshConverterTabFileConverter.ConvertToGlbBytes(
                                entry,
                                worldzoneTimeOfDay,
                                worldzoneScale,
                                ReferenceEquals(entry, visibilityEntry) ? visibilityOverrides : null,
                                includeLevelObjects,
                                skeletons[entry],
                                includeCollisionOverlay,
                                token);
                            if (glb == null || glb.Length == 0 || !GlbHasAnimations(glb))
                            {
                                skipped++;
                            }
                            else
                            {
                                var planned = outputPlan?[entryIndex];
                                var stem = planned?.Stem
                                           ?? MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
                                var entryOutputDir = planned is { } output
                                    ? GetPlannedOutputDirectory(outputDir, output.Subdirectory)
                                    : outputDir;
                                var outputPath = Path.Combine(entryOutputDir, stem + ".gif");
                                RenderGlbToGif(glb, outputPath, size, fps, azimuth, elevation);
                                rendered++;
                            }
                        }
                        catch (OperationCanceledException error) when (token.IsCancellationRequested)
                        {
                            inputFailure(error);
                            cancelled = true;
                            break;
                        }
                        catch (Exception ex)
                        {
                            inputFailure(ex);
                            firstError ??= $"{entry.FileName}: {ex.Message}";
                            skipped++;
                        }

                        processed++;
                        operation.Report(processed, entries.Count);
                        var progress = (double)processed / entries.Count * 100;
                        dispatcher.TryEnqueue(() => operation.SetProgress(progress));
                    }
                }, token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                inputFailure(error);
                cancelled = true;
            }
            catch (Exception ex)
            {
                inputFailure(ex);
                operation.SetStatusResource("Status.MeshGifRenderFailed", ex.Message);
                return;
            }

            if (cancelled || token.IsCancellationRequested)
            {
                operation.SetStatusResource("Status.MeshGifRenderCanceled");
                return;
            }

            var statusKey = (skipped > 0, firstError is not null) switch
            {
                (true, true) => "Status.MeshGifBatchCompletedWithSkippedAndError",
                (true, false) => "Status.MeshGifBatchCompletedWithSkipped",
                (false, true) => "Status.MeshGifBatchCompletedWithError",
                _ => "Status.MeshGifBatchCompleted"
            };

            if (!operation.TrySetSuccessStatusResource(statusKey, rendered, outputDir, skipped, firstError))
            {
                operation.SetStatusResource("Status.MeshGifRenderCanceled");
            }
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>Renders one already-built GLB (the loaded preview) to a GIF.</summary>
    public async Task RenderGifSingleAsync(
        byte[] glbBytes,
        string outputPath,
        int size,
        int fps,
        float azimuth,
        float elevation)
    {
        var inputFailure = captureInputFailure();
        var operation = operationCoordinator.BeginResource("Progress.MeshRenderingGif", indeterminate: true);
        try
        {
            var (frames, duration) = await Task.Run(
                () => RenderGlbToGif(glbBytes, outputPath, size, fps, azimuth, elevation),
                operation.Token);

            if (!operation.TrySetSuccessStatusResource("Status.MeshGifRendered",
                    frames, duration, Path.GetFileName(outputPath)))
            {
                operation.SetStatusResource("Status.MeshGifRenderCanceled");
            }
        }
        catch (OperationCanceledException error)
        {
            inputFailure(error);
            operation.SetStatusResource("Status.MeshGifRenderCanceled");
        }
        catch (Exception ex)
        {
            inputFailure(ex);
            operation.SetStatusResource("Status.MeshGifRenderFailed", ex.Message);
        }
        finally
        {
            operation.Complete();
        }
    }

    private static List<string> RenderGlbToPngs(
        byte[] glbBytes,
        string outputDir,
        string stem,
        int size,
        float azimuth,
        float elevation,
        bool objectReview)
    {
        var tempGlb = GlbScratchFile.Write(glbBytes, "MeshRender");
        try
        {
            IReadOnlyList<RenderView> views = objectReview
                ? GlbRenderPresets.ObjectReview
                : [new RenderView("", azimuth, elevation)];

            var written = new List<string>();
            foreach (var view in views)
            {
                var suffix = view.Name.Length > 0 ? "_" + view.Name : "";
                var pngPath = Path.Combine(outputDir, stem + suffix + ".png");
                GlbRenderer.RenderToFile(tempGlb, pngPath, size, view.Azimuth, view.Elevation);
                written.Add(pngPath);
            }

            return written;
        }
        finally
        {
            GlbScratchFile.TryDelete(tempGlb);
        }
    }

    private static IReadOnlyList<MeshOutputPathPlanner.PlannedOutput> PlanBatchOutputs(
        IReadOnlyList<MeshFileEntry> entries,
        Func<string, string> stemOf)
    {
        var files = entries.Select(static entry => entry.FilePath).ToArray();
        return MeshOutputPathPlanner.Plan(files, stemOf, inputRoot: null);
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
