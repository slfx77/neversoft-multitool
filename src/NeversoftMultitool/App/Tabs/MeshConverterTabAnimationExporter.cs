using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.Media.Models;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;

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
/// <param name="captureInputFailure">Returns the existing workflow receiver before failure becomes a UI status.</param>
internal sealed class MeshConverterTabAnimationExporter(
    MeshConverterTabOperationCoordinator operationCoordinator,
    Func<IEnumerable<AnimationProbe>, ValueTask<AnimationSourceLeaseSet>> acquireSourceLeasesAsync,
    Func<bool> isDisposed,
    Func<ScopedWindowWorkflowServices> captureStatus,
    Func<Action<Exception>> captureInputFailure)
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
        await using var selectorLease = character.HasProject8PspSelectorActions ? character.SourceLifetime?.AcquireLease() : null;
        await using var sourceOwner = new MediaInputOwner(await acquireSourceLeasesAsync(animations));

        var shop = GetShopSource(character, animations);
        var protectedInputs = GetProtectedInputs(character, shop);
        var outputName = SuggestedOutputName(character, shop, animations);
        var retainedXbxTargetRig = character.XbxSkeletonSelection;
        var outputPath = await status.PickSaveFileAsync(
            outputName, status.Localization.Language.Catalog.GetString("Models.Export.FileType.Glb"),
            [".glb"], CancellationToken.None);
        if (isDisposed() || outputPath == null)
        {
            return;
        }

        var operation = operationCoordinator.BeginResource("Progress.MeshAnimationGlb", indeterminate: true);
        try
        {
            // GBA clips animate by morphing, and a glTF weights track addresses
            // every target of the mesh — so each clip is its own file.
            if (character.IsHandheldMorphCharacter)
            {
                await ExportGbaClipFilesAsync(character, animations, outputPath, MeshOutputFormat.Glb, operation,
                    failure => RetainFailedInput(failure, sourceOwner));
                return;
            }

            var result = await Task.Run(
                () => CharacterAnimationConverter.BuildAnimatedGlb(
                    character,
                    animations,
                    visibilityOverrides,
                    animationSourceRig,
                    oneShot,
                    retainedXbxTargetRig,
                    operation.Token),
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

            await ModelExportService.PublishGlbBytesAsync(outputPath, result.GlbBytes,
                validateBeforePublish: () => TransactionalOutputFile.RejectSourceAliases(
                    outputPath, protectedInputs ??
                    [character.NdsSkater?.Source.Backend.ArchivePath ?? character.Source.FileSystemPath],
                    CancellationToken.None),
                cancellationToken: operation.Token);
            if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationExported",
                    animations.Count, Path.GetFileName(outputPath)))
            {
                operation.SetStatusResource("Status.MeshAnimationExportCanceled");
            }
        }
        catch (OperationCanceledException failure)
        {
            RetainFailedInput(failure, sourceOwner);
            operation.SetStatusResource("Status.MeshAnimationExportCanceled");
        }
        catch (Exception ex)
        {
            RetainFailedInput(ex, sourceOwner);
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
    /// <param name="selectPairDestination">The existing dual-format destination and overwrite confirmation, when requested.</param>
    /// <returns>Completion after dismissal or export; admitted failures retain the existing status and cleanup policy.</returns>
    public async Task ExportBlendAsync(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false,
        Func<Task<(string OutputDirectory, string? OutputStem)?>>? selectPairDestination = null)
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

        await using var selectorLease = character.HasProject8PspSelectorActions ? character.SourceLifetime?.AcquireLease() : null;
        await using var sourceOwner = new MediaInputOwner(await acquireSourceLeasesAsync(animations));

        var shop = GetShopSource(character, animations);
        var protectedInputs = GetProtectedInputs(character, shop);
        var outputName = SuggestedOutputName(character, shop, animations);
        var retainedXbxTargetRig = character.XbxSkeletonSelection;
        var format = selectPairDestination is null ? MeshOutputFormat.Blend : MeshOutputFormat.Both;
        string? outputPath;
        if (selectPairDestination is null)
        {
            outputPath = await status.PickSaveFileAsync(
                outputName, status.Localization.Language.Catalog.GetString("Models.Export.FileType.Blender"),
                [".blend"], CancellationToken.None);
        }
        else
        {
            var selected = await selectPairDestination();
            outputPath = selected is { } pair && pair.OutputStem is { } stem
                ? Path.Combine(pair.OutputDirectory, stem + ".blend") : null;
        }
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

        var operation = operationCoordinator.BeginResource(format == MeshOutputFormat.Both
            ? "Progress.MeshAnimationBoth" : "Progress.MeshAnimationBlend", indeterminate: true);
        var published = new List<string>();
        var sourcePath = character.NdsSkater?.Source.Backend.ArchivePath ?? character.Source.FileSystemPath;
        try
        {
            // Same reason as the GLB path: a GBA rider animates by morphing and a
            // weights track addresses every target of the mesh, so a document
            // carries ONE clip. Building all of them into one document silently
            // wrote only the first while reporting the checked count.
            if (character.IsHandheldMorphCharacter)
            {
                await ExportGbaClipFilesAsync(character, animations, outputPath, format, operation,
                    failure => RetainFailedInput(failure, sourceOwner));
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
                    retainedXbxTargetRig,
                    operation.Token);
                if (document == null)
                {
                    throw new InvalidOperationException(error ?? "Convert failed.");
                }

                return ModelExportOperations.Execute(document, new MeshExportRequest
                {
                    OutputDirectory = outputDir,
                    Format = format,
                    OutputStem = outputStem,
                    ProtectedSourcePaths = protectedInputs ?? (sourcePath is null ? [] : [sourcePath]),
                    CancellationToken = operation.Token
                }, outcome => published.AddRange(outcome.OutputPaths));
            }, operation.Token);

            if (result.OutputPaths.Count > 0)
            {
                if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationExported",
                        animations.Count, string.Join(", ", result.OutputPaths.Select(static path => Path.GetFileName(path)))))
                {
                    operation.SetStatusResource("Status.MeshAnimationExportCanceled");
                }
            }
            else
            {
                operation.SetStatusResource("Status.MeshAnimationBlendNoOutput");
            }
        }
        catch (OperationCanceledException failure)
        {
            RetainFailedInput(failure, sourceOwner);
            if (published.Count > 0)
            {
                operation.SetStatusResource("Status.MeshAnimationCanceledWithOutputs", string.Join(", ", published));
            }
            else
            {
                operation.SetStatusResource("Status.MeshAnimationExportCanceled");
            }
        }
        catch (Exception ex)
        {
            RetainFailedInput(ex, sourceOwner);
            if (published.Count > 0)
            {
                operation.SetStatusResource("Status.MeshAnimationFailedWithOutputs", ex.Message, string.Join(", ", published));
            }
            else
            {
                operation.SetStatusResource("Status.MeshAnimationBlendFailed", ex.Message);
            }
        }
        finally
        {
            operation.Complete();
        }
    }

    private static Thps4PcShopAnimationSource? GetShopSource(
        MeshFileEntry character, IReadOnlyList<AnimationProbe> animations) =>
        animations is [{ Source: Thps4PcShopAnimationSource source }] && ReferenceEquals(source.Character, character)
            ? source
            : null;

    private static IReadOnlyList<string?>? GetProtectedInputs(MeshFileEntry character, Thps4PcShopAnimationSource? shop)
        => character.PspRemixPortrait is { Project8PortraitModel: not null } psp
            ? PspProject8SkaterPortraitModel.ProtectedInputs(psp)
            : shop?.ProtectedInputs();

    private static string SuggestedOutputName(MeshFileEntry character, Thps4PcShopAnimationSource? shop,
        IReadOnlyList<AnimationProbe> animations)
    {
        if (shop is not null)
        {
            return $"{character.NamedSkaterId}__{shop.Clip.Name}";
        }
        if (animations is [{ Source: Project8PspSelectorAnimationSource action }] &&
            ReferenceEquals(action.Character, character))
        {
            return $"{character.NamedSkaterId}__{action.Name}";
        }
        if (character.NdsSkater is { } skater && animations is [{ Source: NdsAnimationSource clip }] &&
            ReferenceEquals(clip.ModelSource, skater.Source))
        {
            return FormattableString.Invariant($"{skater.Id}_clip_{clip.ClipIndex:D3}");
        }
        return Path.GetFileName(MeshConverterTabFileScanner.StripCompoundExtension(character.FileName));
    }

    /// <summary>Retains unfinished writers and selected animation leases before the workflow projects or reports failure.</summary>
    /// <param name="failure">The original processing or cancellation failure with fully published retirement markers.</param>
    /// <param name="sourceOwner">The current action's selected animation sources, retained by a lease only when needed.</param>
    private void RetainFailedInput(Exception failure, MediaInputOwner sourceOwner)
    {
        if (DdxCompanionTextureCache.GetRetirement(failure) is { } pending)
        {
            failure.Data[DdxCompanionTextureCache.RetirementDataKey] =
                new MediaInputOwner(pending, sourceOwner.AcquireLease());
        }
        captureInputFailure()(failure);
    }

    /// <summary>Runs captured GBA clips through portable processing while the original action retains its source leases.</summary>
    /// <param name="character">Original selected character and model source.</param>
    /// <param name="animations">Selected probes in pane order; original same-source deduplication is retained.</param>
    /// <param name="outputPath">Picked base path; each clip retains its original filename suffix.</param>
    /// <param name="format">Original GLB or Blender choice.</param>
    /// <param name="operation">Existing admitted UI operation, token and guarded status authority.</param>
    /// <param name="captureFailure">Retains failed process and selected-source ownership before result presentation.</param>
    /// <returns>Completion after processing drains and its partial outcomes are reported.</returns>
    private static async Task ExportGbaClipFilesAsync(MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations, string outputPath, MeshOutputFormat format,
        MeshConverterTabOperationCoordinator.Operation operation, Action<Exception> captureFailure)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(directory))
        {
            operation.SetStatusResource("Status.MeshAnimationGbaNoClips");
            return;
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var archivePath = character.IsZodiacRider && character.Source is ArchiveAssetSource zodiac
            ? zodiac.Backend.ArchivePath
            : null;
        var clips = CharacterAnimationConverter.GbaClipIndices(character, animations)
            .Select(index => new GbaClipExportRequest(character.Source, fileName,
                NeversoftMultitool.Core.Formats.Mesh.Detection.MeshTypeDetector.GetStem(fileName),
                index, directory, stem, format, GltfExportIntent.Viewer, ProtectedSourcePath: archivePath,
                SourceKind: character.IsZodiacRider ? ModelSourceKind.ZodiacRider : ModelSourceKind.GbaModel,
                ZodiacOutfitIndex: character.ZodiacOutfitIndex)).ToArray();
        // Do not cancel the scheduling task: even cancellation before admission needs an empty per-clip receipt.
        var result = await Task.Run(() => GbaClipExportOperations.ExecuteBatchAsync(clips, format, operation.Token), CancellationToken.None);
        if (result.Failure is { } failure)
        {
            captureFailure(failure);
        }
        ReportGbaResult(result, Path.GetFileName(outputPath), operation);
    }

    /// <summary>Reports confirmed writes, skipped identities and the original fail-stop error without losing partial success.</summary>
    /// <param name="result">Portable processing receipt after its borrowed source work drains.</param>
    /// <param name="pickedName">Original selected base filename.</param>
    /// <param name="operation">Existing UI authority; stale actions cannot overwrite a newer status.</param>
    private static void ReportGbaResult(GbaClipExportBatchResult result, string pickedName,
        MeshConverterTabOperationCoordinator.Operation operation)
    {
        var written = result.Results.Count(item => item.Result.Export.OutputPaths.Count > 0);
        var skipped = result.Results.Count(item => item.Result.SkipReason is not null);
        var notCompleted = result.Items.Count - result.Results.Count;
        // Source names, native indices and converter diagnostics are raw data, retained under the localized summary.
        var diagnostics = result.Results.Where(item => item.Result.SkipReason is not null)
            .Select(item => $"{item.Input.Source.EntryName} [{item.Input.ClipIndex}]: {item.Result.SkipReason}").ToList();
        if (result.Failure is { } failure)
        {
            var identity = result.InterruptedIndex is { } index
                ? $"{result.Items[index].Source.EntryName} [{result.Items[index].ClipIndex}]: " : "";
            diagnostics.Add(identity + failure.Message);
        }
        var detail = string.Join(Environment.NewLine, diagnostics);
        if (result.Failure is OperationCanceledException)
        {
            operation.SetStatusResource("Status.MeshAnimationGbaCanceledPartial",
                written, result.Items.Count, pickedName, skipped, notCompleted, detail);
        }
        else if (result.Failure is not null)
        {
            operation.SetStatusResource("Status.MeshAnimationGbaFailedPartial",
                written, result.Items.Count, pickedName, skipped, notCompleted, detail);
        }
        else if (!operation.TrySetSuccessStatusResource("Status.MeshAnimationGbaCompleted",
                     written, result.Items.Count, pickedName, skipped, detail))
        {
            operation.SetStatusResource("Status.MeshAnimationGbaCanceledPartial",
                written, result.Items.Count, pickedName, skipped, notCompleted, detail);
        }
    }
}
