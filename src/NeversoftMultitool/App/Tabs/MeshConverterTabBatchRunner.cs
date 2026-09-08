using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool;

/// <summary>
///     Sequential batch operations over the merged tab's CHECKED file entries:
///     Convert (the loop that used to live in ConvertButton_Click), batch PNG
///     renders, and batch GIF renders (headless rasterizer, skipping GLBs with
///     no animation clips). Uses the tab-wide operation coordinator for the
///     Convert↔Cancel swap and progress surface.
/// </summary>
internal sealed class MeshConverterTabBatchRunner(
    MeshConverterTabOperationCoordinator operationCoordinator,
    DispatcherQueue dispatcher)
{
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
        var skeletons = CaptureSkeletonSelections(entries);
        var operation = operationCoordinator.Begin("Converting meshes");
        try
        {
            operation.TryApply(() =>
            {
                foreach (var file in entries)
                {
                    file.TriangleCount = 0;
                    file.Status = ExtractionStatus.Pending;
                }
            });

            var stopwatch = Stopwatch.StartNew();
            var filesProcessed = 0;
            var totalTriangles = 0;
            var totalConverted = 0;
            var totalFiles = entries.Count;
            string? firstError = null;
            var cancelled = false;
            MeshFileEntry? cancelledEntry = null;
            var token = operation.Token;
            var outputPlan = entries.Count > 1
                ? PlanBatchOutputs(entries, MeshBatchOutputNaming.ConversionStem)
                : null;

            try
            {
                await Task.Run(() =>
                {
                    for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                    {
                        var entry = entries[entryIndex];
                        if (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }

                        dispatcher.TryEnqueue(() =>
                            operation.TryApply(() => entry.Status = ExtractionStatus.Processing));

                        try
                        {
                            var planned = outputPlan?[entryIndex];
                            var entryOutputDir = planned is { } output
                                ? GetPlannedOutputDirectory(outputDir, output.Subdirectory)
                                : outputDir;
                            var result = MeshConverterTabFileConverter.ConvertFile(
                                entry,
                                entryOutputDir,
                                worldzoneTimeOfDay,
                                worldzoneScale,
                                outputFormat,
                                outputStem: planned?.Stem ?? singleOutputStem,
                                visibilityOverrides: ReferenceEquals(entry, visibilityEntry)
                                    ? visibilityOverrides
                                    : null,
                                includeLevelObjects: includeLevelObjects,
                                xbxSkeletonSelection: skeletons[entry],
                                includeCollisionOverlay: includeCollisionOverlay,
                                cancellationToken: token);
                            if (result.OutputPaths.Count == 0)
                            {
                                throw new InvalidOperationException("Mesh conversion produced no output.");
                            }

                            Interlocked.Add(ref totalTriangles, result.Triangles);
                            Interlocked.Increment(ref totalConverted);

                            var processed = Interlocked.Increment(ref filesProcessed);
                            operation.Report(processed, totalFiles);
                            dispatcher.TryEnqueue(() => operation.SetProgress(
                                (double)processed / totalFiles * 100,
                                () =>
                                {
                                    entry.TriangleCount = result.Triangles;
                                    entry.Status = ExtractionStatus.Done;
                                }));
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            cancelledEntry = entry;
                            break;
                        }
                        catch (Exception ex)
                        {
                            firstError ??= ex.Message;
                            var processed = Interlocked.Increment(ref filesProcessed);
                            operation.Report(processed, totalFiles);
                            dispatcher.TryEnqueue(() => operation.SetProgress(
                                (double)processed / totalFiles * 100,
                                () => entry.Status = ExtractionStatus.Error));
                        }
                    }
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                operation.SetStatus($"Conversion failed: {ex.Message}");
                return;
            }

            if (cancelled || token.IsCancellationRequested)
            {
                operation.TryApply(() =>
                {
                    if (cancelledEntry != null)
                    {
                        cancelledEntry.Status = ExtractionStatus.Pending;
                    }
                });
                operation.SetStatus("Conversion cancelled");
                return;
            }

            stopwatch.Stop();
            operation.SetProgress(100);

            var status = $"Converted {totalConverted}/{totalFiles} files " +
                         $"({totalTriangles:N0} triangles) in {stopwatch.Elapsed.TotalSeconds:F2}s";
            if (firstError != null)
            {
                status += $". First error: {firstError}";
            }

            if (!operation.TrySetSuccessStatus(status))
            {
                operation.SetStatus("Conversion cancelled");
            }
        }
        finally
        {
            operation.Complete();
        }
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
        var skeletons = CaptureSkeletonSelections(entries);
        var operation = operationCoordinator.Begin("Rendering PNGs");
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
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }
                        catch (Exception ex)
                        {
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
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                operation.SetStatus($"PNG render failed: {ex.Message}");
                return;
            }

            if (cancelled || token.IsCancellationRequested)
            {
                operation.SetStatus("PNG render cancelled");
                return;
            }

            var status = $"Rendered {rendered} model(s) → {outputDir}";
            if (skipped > 0)
            {
                status += $", {skipped} skipped";
            }

            if (firstError != null)
            {
                status += $". First error: {firstError}";
            }

            if (!operation.TrySetSuccessStatus(status))
            {
                operation.SetStatus("PNG render cancelled");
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
        var operation = operationCoordinator.Begin("Rendering PNG", indeterminate: true);
        try
        {
            var outputs = await Task.Run(
                () => RenderGlbToPngs(glbBytes, outputDir, stem, size, azimuth, elevation, objectReview),
                operation.Token);

            var status = outputs.Count == 1
                ? $"Rendered → {Path.GetFileName(outputs[0])}"
                : $"Rendered {outputs.Count} views → {outputDir}";
            if (!operation.TrySetSuccessStatus(status))
            {
                operation.SetStatus("Render cancelled");
            }
        }
        catch (OperationCanceledException)
        {
            operation.SetStatus("Render cancelled");
        }
        catch (Exception ex)
        {
            operation.SetStatus($"Render failed: {ex.Message}");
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
        var skeletonSelection = entry.XbxSkeletonSelection;
        var operation = operationCoordinator.Begin("Rendering PNG", indeterminate: true);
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

            var status = outputs.Count == 1
                ? $"Rendered → {Path.GetFileName(outputs[0])}"
                : $"Rendered {outputs.Count} views → {outputDir}";
            if (!operation.TrySetSuccessStatus(status))
            {
                operation.SetStatus("Render cancelled");
            }
        }
        catch (OperationCanceledException)
        {
            operation.SetStatus("Render cancelled");
        }
        catch (Exception ex)
        {
            operation.SetStatus($"Render failed: {ex.Message}");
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
        var skeletons = CaptureSkeletonSelections(entries);
        var operation = operationCoordinator.Begin("Rendering GIFs");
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
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }
                        catch (Exception ex)
                        {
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
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                operation.SetStatus($"GIF render failed: {ex.Message}");
                return;
            }

            if (cancelled || token.IsCancellationRequested)
            {
                operation.SetStatus("GIF render cancelled");
                return;
            }

            var status = $"Rendered {rendered} GIF(s) → {outputDir}";
            if (skipped > 0)
            {
                status += $", skipped {skipped} (no animation / no geometry)";
            }

            if (firstError != null)
            {
                status += $". First error: {firstError}";
            }

            if (!operation.TrySetSuccessStatus(status))
            {
                operation.SetStatus("GIF render cancelled");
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
        var operation = operationCoordinator.Begin("Rendering GIF", indeterminate: true);
        try
        {
            var (frames, duration) = await Task.Run(
                () => RenderGlbToGif(glbBytes, outputPath, size, fps, azimuth, elevation),
                operation.Token);

            if (!operation.TrySetSuccessStatus(
                    $"Rendered {frames} frames ({duration:0.00}s) → {Path.GetFileName(outputPath)}"))
            {
                operation.SetStatus("GIF render cancelled");
            }
        }
        catch (OperationCanceledException)
        {
            operation.SetStatus("GIF render cancelled");
        }
        catch (Exception ex)
        {
            operation.SetStatus($"GIF render failed: {ex.Message}");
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

    private static IReadOnlyDictionary<MeshFileEntry, XbxSkeletonSelection?> CaptureSkeletonSelections(
        IReadOnlyList<MeshFileEntry> entries) =>
        entries.ToDictionary(
            static entry => entry,
            static entry => entry.XbxSkeletonSelection);
}
