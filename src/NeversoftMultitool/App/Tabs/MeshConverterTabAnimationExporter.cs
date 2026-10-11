using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.WinUI.Workflows;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

/// <summary>
///     Animated GLB / Blend export for the merged tab's Animations pane
///     (ported from the Character Preview tab). Exports the checked,
///     skeleton-matching animations of the selected character. Shares the
///     tab's progress bar and Cancel button.
/// </summary>
/// <param name="operationCoordinator">The pane's existing progress and cancellation owner.</param>
/// <param name="acquireSourceLeasesAsync">Retains the selected animation sources before asynchronous destination selection.</param>
/// <param name="isDisposed">Rejects picker continuations after the owning pane begins retirement.</param>
/// <param name="captureStatus">Returns the status captured by the existing admitted export action.</param>
internal sealed class MeshConverterTabAnimationExporter(
    MeshConverterTabOperationCoordinator operationCoordinator,
    Func<IEnumerable<AnimationProbe>, ValueTask<AnimationSourceLeaseSet>> acquireSourceLeasesAsync,
    Func<bool> isDisposed,
    Func<ScopedWindowWorkflowServices> captureStatus)
{
    /// <summary>Exports the captured character and clips after selecting a path without creating an empty base file.</summary>
    /// <param name="character">The character and resolved target rig retained by the export action.</param>
    /// <param name="animations">The selected matching clips whose source leases remain held across the picker and writer.</param>
    /// <param name="visibilityOverrides">The captured visibility choices, or null for source defaults.</param>
    /// <param name="animationSourceRig">The captured source rig, when applicable.</param>
    /// <param name="oneShot">Whether to preserve the existing one-shot playback conversion choice.</param>
    /// <returns>Completion after dismissal or export; admitted failures retain the existing status and cleanup policy.</returns>
    public async Task ExportGlbAsync(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false)
    {
        if (isDisposed())
        {
            return;
        }
        var status = captureStatus();
        if (animations.Count == 0)
        {
            status.SetStatusResource("Status.MeshAnimationNoChecked");
            return;
        }

        // Acquire synchronously before the save picker yields to the UI. A row
        // or character switch may then request catalog disposal without closing
        // archive handles beneath the eventual deferred decode.
        await using var sourceLeases = await acquireSourceLeasesAsync(animations);

        var characterStem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
        var retainedXbxTargetRig = character.XbxSkeletonSelection;
        var outputPath = await status.PickSaveFileAsync(
            Path.GetFileName(characterStem), "glTF model", [".glb"], CancellationToken.None);
        if (isDisposed() || outputPath == null)
        {
            return;
        }

        var operation = operationCoordinator.BeginResource("Progress.MeshAnimationGlb", indeterminate: true);
        try
        {
            // GBA clips animate by morphing, and a glTF weights track addresses
            // every target of the mesh — so each clip is its own file.
            if (character.IsGbaModel)
            {
                var written = await Task.Run(
                    () => ExportGbaClipFiles(
                        character, animations, outputPath, MeshOutputFormat.Glb, operation.Token),
                    operation.Token);
                if (written > 0)
                {
                    if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationGbaClipsExported",
                            written, Path.GetFileName(outputPath)))
                    {
                        operation.SetStatusResource("Status.MeshAnimationExportCanceled");
                    }
                }
                else
                {
                    operation.SetStatusResource("Status.MeshAnimationGbaNoClips");
                }
                return;
            }

            var result = await Task.Run(
                () => CharacterAnimationConverter.BuildAnimatedGlb(
                    character,
                    animations,
                    visibilityOverrides,
                    animationSourceRig,
                    oneShot,
                    retainedXbxTargetRig),
                operation.Token);

            if (result.GlbBytes == null)
            {
                if (result.Error is { } error)
                {
                    operation.SetStatusResource("Status.MeshAnimationDiagnostic", error);
                }
                else
                {
                    operation.SetStatusResource("Status.MeshAnimationConversionFailed");
                }
                return;
            }

            await File.WriteAllBytesAsync(outputPath, result.GlbBytes, operation.Token);
            if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationExported",
                    animations.Count, Path.GetFileName(outputPath)))
            {
                operation.SetStatusResource("Status.MeshAnimationExportCanceled");
            }
        }
        catch (OperationCanceledException)
        {
            operation.SetStatusResource("Status.MeshAnimationExportCanceled");
        }
        catch (Exception ex)
        {
            operation.SetStatusResource("Status.MeshAnimationExportFailed", ex.Message);
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>Exports the captured character and clips after selecting a path without creating an empty base file.</summary>
    /// <param name="character">The character and resolved target rig retained by the export action.</param>
    /// <param name="animations">The selected matching clips whose source leases remain held across the picker and writer.</param>
    /// <param name="visibilityOverrides">The captured visibility choices, or null for source defaults.</param>
    /// <param name="animationSourceRig">The captured source rig, when applicable.</param>
    /// <param name="oneShot">Whether to preserve the existing one-shot playback conversion choice.</param>
    /// <returns>Completion after dismissal or export; admitted failures retain the existing status and cleanup policy.</returns>
    public async Task ExportBlendAsync(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false)
    {
        if (isDisposed())
        {
            return;
        }
        var status = captureStatus();
        if (animations.Count == 0)
        {
            status.SetStatusResource("Status.MeshAnimationNoChecked");
            return;
        }

        await using var sourceLeases = await acquireSourceLeasesAsync(animations);

        var characterStem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
        var retainedXbxTargetRig = character.XbxSkeletonSelection;
        var outputPath = await status.PickSaveFileAsync(
            Path.GetFileName(characterStem), "Blender model", [".blend"], CancellationToken.None);
        if (isDisposed() || outputPath == null)
        {
            return;
        }

        var outputDir = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDir))
        {
            return;
        }

        var outputStem = Path.GetFileNameWithoutExtension(outputPath);

        var operation = operationCoordinator.BeginResource("Progress.MeshAnimationBlend", indeterminate: true);
        try
        {
            // Same reason as the GLB path: a GBA rider animates by morphing and a
            // weights track addresses every target of the mesh, so a document
            // carries ONE clip. Building all of them into one document silently
            // wrote only the first while reporting the checked count.
            if (character.IsGbaModel)
            {
                var writtenClips = await Task.Run(
                    () => ExportGbaClipFiles(
                        character, animations, outputPath, MeshOutputFormat.Blend, operation.Token),
                    operation.Token);
                if (writtenClips > 0)
                {
                    if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationGbaClipsExported",
                            writtenClips, Path.GetFileName(outputPath)))
                    {
                        operation.SetStatusResource("Status.MeshAnimationExportCanceled");
                    }
                }
                else
                {
                    operation.SetStatusResource("Status.MeshAnimationGbaNoClips");
                }
                return;
            }

            var result = await Task.Run(() =>
            {
                var (document, error) = CharacterAnimationConverter.BuildDocument(
                    character,
                    animations,
                    visibilityOverrides,
                    animationSourceRig,
                    oneShot,
                    retainedXbxTargetRig);
                if (document == null)
                {
                    throw new InvalidOperationException(error ?? "Convert failed.");
                }

                return ModelExportService.Export(document, new MeshExportRequest
                {
                    OutputDirectory = outputDir,
                    Format = MeshOutputFormat.Blend,
                    OutputStem = outputStem,
                    CancellationToken = operation.Token
                });
            }, operation.Token);

            if (result.OutputPaths.Count > 0)
            {
                if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationExported",
                        animations.Count, Path.GetFileName(result.OutputPaths[0])))
                {
                    operation.SetStatusResource("Status.MeshAnimationExportCanceled");
                }
            }
            else
            {
                operation.SetStatusResource("Status.MeshAnimationBlendNoOutput");
            }
        }
        catch (OperationCanceledException)
        {
            operation.SetStatusResource("Status.MeshAnimationExportCanceled");
        }
        catch (Exception ex)
        {
            operation.SetStatusResource("Status.MeshAnimationBlendFailed", ex.Message);
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>
    ///     Writes one file per selected GBA clip, named after the picked file plus
    ///     the clip. A clip that fails to build is skipped rather than aborting
    ///     the others. Returns how many files were written.
    /// </summary>
    /// <remarks>
    ///     Both output formats come through here because the reason is the format's,
    ///     not the writer's: a GBA rider (THPS2's skater, THPS3's rider) has no
    ///     skeleton, so a clip is a set of morph targets and a weights track that
    ///     addresses every one of them — a document carries exactly one clip.
    /// </remarks>
    private static int ExportGbaClipFiles(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        string outputPath,
        MeshOutputFormat format,
        CancellationToken token)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(directory))
        {
            return 0;
        }

        var stem = Path.GetFileNameWithoutExtension(outputPath);

        var written = 0;
        foreach (var clip in CharacterAnimationConverter.GbaClipIndices(character, animations))
        {
            token.ThrowIfCancellationRequested();
            var (document, _) = CharacterAnimationConverter.BuildGbaClip(character, clip);
            if (document == null)
            {
                continue;
            }

            var name = SanitizeClipName(document.Animations[0].Name);
            if (format == MeshOutputFormat.Glb)
            {
                // The GLB path writes the bytes itself so the file lands beside the
                // picked path with the clip suffix, exactly as before.
                var (glb, triangles) = ModelExportService.BuildGlbBytes(document);
                if (glb == null || triangles == 0)
                {
                    continue;
                }

                File.WriteAllBytes(Path.Combine(directory, $"{stem}__{name}.glb"), glb);
                written++;
                continue;
            }

            var result = ModelExportService.Export(document, new MeshExportRequest
            {
                OutputDirectory = directory,
                Format = format,
                OutputStem = $"{stem}__{name}",
                CancellationToken = token
            });
            if (result.OutputPaths.Count > 0)
            {
                written++;
            }
        }

        return written;
    }

    /// <summary>Preserves ASCII letters and digits while replacing other clip-name characters with underscores.</summary>
    /// <param name="name">The original animation name used in the existing per-clip output filename.</param>
    /// <returns>The original naming policy's sanitized value with leading and trailing underscores removed.</returns>
    private static string SanitizeClipName(string name)
    {
        return new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
    }
}
