using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     Owns the merged tab's Animations pane: skeleton resolution + animation
///     discovery for the selected character, the (bone-count-filtered) list,
///     manual folder/archive additions, and select-all/none. Ported from the
///     Character Preview tab; the filter change is deliberate — mismatched
///     animations are hidden by default instead of merely greyed out, with a
///     "Show all" toggle to bring them back. The filter combo can additionally
///     hide single-frame pose slots; hidden rows are excluded from select-all
///     and from export.
/// </summary>
internal sealed class MeshConverterTabAnimationPanel(
    TextBlock statusText,
    FrameworkElement sourceRigControls,
    TextBlock sourceRigText,
    Button chooseSourceRigButton,
    Button chooseArchiveSourceRigButton,
    Button clearSourceRigButton,
    Button addFolderButton,
    Button addArchiveButton,
    Button exportGlbButton,
    Button exportBlendButton,
    FrameworkElement bankControls,
    CheckBox showAllCheckBox,
    CheckBox oneShotCheckBox,
    ComboBox filterCombo,
    Func<bool> blendExportAvailable) : IDisposable, IAsyncDisposable
{
    private readonly List<AnimationProbe> _allProbes = [];
    private readonly List<ArchiveAnimationCatalog> _archiveCatalogs = [];
    private readonly HashSet<ArchiveAnimationCatalog> _failedArchiveCatalogs = [];
    private readonly HashSet<Task> _catalogRetirements = [];
    private readonly Lock _animationLeaseGate = new();
    private readonly HashSet<Task> _animationLeaseReads = [];
    private readonly HashSet<MediaInputOwner> _failedAnimationLeases = [];

    private readonly Dictionary<AssetSource, ArchiveAnimationCatalog> _archiveProbeOwners =
        new(ReferenceEqualityComparer.Instance);

    private bool _characterReady;
    private CancellationTokenSource? _loadCts;
    private long _stateGeneration;
    private readonly HashSet<Task> _sourceReads = [];
    private readonly List<MediaInputLease> _failedSourceLeases = [];
    private IWindowWorkflowServices? _windowServices;
    private bool _disposed;
    private Task? _disposeTask;

    /// <summary>Borrows the owning window's workflow and localization services for input selection and retained status text.</summary>
    /// <param name="windowServices">The initial window scope retained by the containing pane.</param>
    /// <exception cref="ArgumentNullException">The borrowed window services are null.</exception>
    /// <exception cref="ObjectDisposedException">The animation panel has begun retirement.</exception>
    /// <exception cref="InvalidOperationException">A different window service owner is already configured.</exception>
    internal void ConfigureWindowServices(IWindowWorkflowServices windowServices)
    {
        ArgumentNullException.ThrowIfNull(windowServices);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_windowServices is not null && !ReferenceEquals(_windowServices, windowServices))
        {
            throw new InvalidOperationException("The animation panel cannot change its window service owner.");
        }
        _windowServices = windowServices;
        Localization.SetContext(statusText, windowServices.Localization);
        Localization.SetContext(sourceRigText, windowServices.Localization);
    }

    /// <summary>Gets the borrowed window services for capture inside an admitted source read.</summary>
    /// <exception cref="InvalidOperationException">The containing pane has not configured its window services.</exception>
    private IWindowWorkflowServices WindowServices => _windowServices
        ?? throw new InvalidOperationException("The animation panel requires its owning window workflow services.");

    public ObservableCollection<AnimationListEntry> Animations { get; } = [];

    public MeshFileEntry? Character { get; private set; }
    public SkaAnimationSourceRig? SourceRig { get; private set; }

    public int? EffectiveAnimationBoneCount =>
        SourceRig?.BoneCount ?? Character?.SkeletonBoneCount;

    private bool HasRequiredSourceRig =>
        Character == null
        || !SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(
            Character.ExactXbxAnimationTarget)
        || SourceRig != null;

    /// <summary>Requires an admitted indexed actor or resolved target rig before previewing a clip.</summary>
    public bool CanPreviewAnimation => Character?.HasIndexedNdsSkaterClips == true
        ? _characterReady
        : AnimationPanelOperationControlState.CanPreviewAnimation(Character?.SkeletonBoneCount, HasRequiredSourceRig);

    /// <summary>The animation to auto-preview after discovery and target-rig admission, or null for static fallback.</summary>
    public AnimationListEntry? FirstMatch =>
        CanPreviewAnimation
            ? Animations.FirstOrDefault(entry => entry.MatchesSkeleton && (Character switch
            {
                { HasIndexedNdsSkaterClips: true, NdsSkater: { } actor } =>
                    entry.Probe.Source is NdsAnimationSource source && ReferenceEquals(source.ModelSource, actor.Source) &&
                    source.ClipIndex == actor.PoseClipIndex,
                { HasThps4PcShopClips: true } => entry.Probe.Source is Thps4PcShopAnimationSource { IsDefault: true },
                _ => true
            }))
            : null;

    public AnimationListEntry? ActiveEntry => Animations.FirstOrDefault(a => a.IsActive);

    private bool UsesActiveClipExport => Character is { HasThps4PcShopClips: true } or { HasIndexedNdsSkaterClips: true };

    /// <summary>Filter combo index 1 = hide single-frame pose slots.</summary>
    private bool HideSinglePoses => !UsesActiveClipExport && filterCombo.SelectedIndex == 1;

    /// <summary>Starts observed retirement for legacy callers; window shutdown awaits <see cref="DisposeAsync"/>.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Reports cleanup failures while keeping failed source handles available for another retirement attempt.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Animation panel retirement failed: {0}", error); }
    }

    /// <summary>Stops new reads and drains workers and pickers before retiring animation catalogs and source leases.</summary>
    /// <returns>A shared retirement attempt; a failed attempt can be retried on the same panel.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null || _disposeTask.IsFaulted || _disposeTask.IsCanceled)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _disposed = true;
            _stateGeneration++;
            _ = CompleteDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Attempts every retirement step without losing a failed final source lease.</summary>
    /// <param name="completion">The marker published before cancellation can invoke application callbacks.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        try { CancelPendingLoad(); }
        catch (Exception error) { failures.Add(error); }
        try { await Task.WhenAll(_sourceReads.ToArray()); }
        catch (OperationCanceledException) { /* Canceled browsing reads have already released their leases. */ }
        catch (Exception error) { failures.Add(error); }
        RetireArchiveCatalogs();
        try { await Task.WhenAll(_catalogRetirements.ToArray()); }
        catch (Exception error) { failures.Add(error); }
        Task[] animationReads;
        lock (_animationLeaseGate) { animationReads = [.. _animationLeaseReads]; }
        await Task.WhenAll(animationReads);
        foreach (var catalog in _failedArchiveCatalogs.ToArray())
        {
            try { await catalog.DisposeAsync(); _failedArchiveCatalogs.Remove(catalog); }
            catch (Exception error) { failures.Add(error); }
        }
        MediaInputOwner[] failedAnimationLeases;
        lock (_animationLeaseGate) { failedAnimationLeases = [.. _failedAnimationLeases]; }
        foreach (var owner in failedAnimationLeases)
        {
            try
            {
                await owner.DisposeAsync();
                lock (_animationLeaseGate) { _failedAnimationLeases.Remove(owner); }
            }
            catch (Exception error) { failures.Add(error); }
        }
        foreach (var lease in _failedSourceLeases.ToArray())
        {
            try { await lease.DisposeAsync(); _failedSourceLeases.Remove(lease); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Animation panel retirement failed.", failures));
        }
    }

    /// <summary>Clears the current character and publishes the caller's unchanged raw reset hint.</summary>
    /// <param name="status">The existing source or diagnostic hint, with any former live binding retired.</param>
    public void Reset(string status) => ResetCore(status, null);

    /// <summary>Clears the current character and retains an immutable reset hint for the owning window's display language.</summary>
    /// <param name="status">The captured raw or resource expression, independent of later source or selection changes.</param>
    /// <exception cref="ArgumentNullException">The retained status is null.</exception>
    public void Reset(DocumentText status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ResetCore(null, status);
    }

    /// <summary>Preserves the existing reset sequence while changing only the status presentation.</summary>
    /// <param name="rawStatus">The legacy caller hint when no retained expression was supplied.</param>
    /// <param name="localizedStatus">The optional immutable expression rendered by the existing window controller.</param>
    private void ResetCore(string? rawStatus, DocumentText? localizedStatus)
    {
        if (_disposed)
        {
            return;
        }
        _stateGeneration++;
        CancelPendingLoad();
        Character = null;
        SourceRig = null;
        _characterReady = false;
        RetireArchiveCatalogs();
        _allProbes.Clear();
        Animations.Clear();
        if (localizedStatus is null)
        {
            LiveText.SetValue(statusText, TextBlock.TextProperty, rawStatus);
        }
        else
        {
            WindowServices.Localization.Bind(statusText, TextBlock.TextProperty, localizedStatus.Resolve);
        }
        sourceRigControls.Visibility = Visibility.Collapsed;
        LiveText.Bind(sourceRigText, TextBlock.TextProperty, "UI.AnimationRigCharacterSkeleton");
        ToolTipService.SetToolTip(sourceRigText, null);
        ApplyOperationControlState(operationActive: false);
        exportGlbButton.IsEnabled = false;
        exportBlendButton.IsEnabled = false;
    }

    /// <summary>
    ///     Resolves the skeleton and discovers animations for a character.
    ///     Returns true when discovery completed (not cancelled/superseded).
    /// </summary>
    public Task<bool> LoadForCharacterAsync(MeshFileEntry entry) =>
        RunSourceReadAsync(entry, () => LoadForCharacterCoreAsync(entry));

    /// <summary>Resolves the selected character while its original archive owner is retained by the outer operation.</summary>
    /// <param name="entry">The captured character row and source.</param>
    /// <returns>True only when the current character received its discovered animations.</returns>
    private async Task<bool> LoadForCharacterCoreAsync(MeshFileEntry entry)
    {
        var expectedTargetRig = entry.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation(entry);
        var token = cts.Token;
        try
        {
            Character = entry;
            SourceRig = null;
            _characterReady = false;
            RetireArchiveCatalogs();
            _allProbes.Clear();
            Animations.Clear();
            exportGlbButton.IsEnabled = false;
            exportBlendButton.IsEnabled = false;
            sourceRigControls.Visibility = entry.SupportsAnimationSourceRig
                ? Visibility.Visible
                : Visibility.Collapsed;
            LiveText.Bind(sourceRigText, TextBlock.TextProperty,
                SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(entry.ExactXbxAnimationTarget)
                    ? "AnimationPanel.SourceRigRequired"
                    : "UI.AnimationRigCharacterSkeleton");
            ToolTipService.SetToolTip(sourceRigText, null);
            ApplyOperationControlState(operationActive: true);
            LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.ResolvingSkeleton");
            var (boneCount, probes) = await Task.Run(() =>
            {
                if (entry.HasThps4PcShopClips && entry.Thps4PcSkater is { } actor)
                {
                    var shop = Thps4PcShopAnimationSource.Discover(entry, actor, token);
                    return ((int?)shop.BoneCount, shop.Probes);
                }

                if (entry.NdsSkater is { IndexedFrameCounts: { Count: > 0 } frameCounts } dsActor)
                {
                    IReadOnlyList<AnimationProbe> indexed = NdsSkaterModel.ListIndexedClips(dsActor, token)
                        .Select(index =>
                        {
                            var frameCount = frameCounts[index];
                            var name = NdsSkaterModel.ActionName(dsActor, index);
                            return new AnimationProbe(new NdsAnimationSource(dsActor.Source, index), name,
                                (frameCount - 1) / NdsAnimatedModelWriter.FramesPerSecond,
                                BoneCount: null, MatchesSkeleton: true, FrameCount: frameCount);
                        }).ToArray();
                    return ((int?)null, indexed);
                }

                var bc = entry.SkeletonProbed
                    ? entry.SkeletonBoneCount
                    : CharacterAnimationConverter.GetSkeletonBoneCount(entry, expectedTargetRig);
                // Discovery of PSP clips requires the same scan-owned CUT rig
                // captured before this worker began. A replacement manual rig
                // must never acquire authored animation ownership by suffix.
                IReadOnlyList<AnimationProbe> anims =
                    entry.Format.StartsWith("PSP (", StringComparison.Ordinal)
                    && expectedTargetRig?.IsAuthoredPspCut != true
                        ? []
                        : AnimationDiscovery.FindForCharacter(entry.Source, bc, token);
                return (bc, anims);
            }, token);

            if (!IsCurrentOperation(entry, expectedTargetRig, cts, generation))
            {
                return false;
            }

            entry.SkeletonBoneCount = boneCount;
            entry.SkeletonProbed = true;
            _characterReady = true;
            // This first N64 slice is embedded-only. Do not let the manual
            // SKA/PSX bank pickers imply unsupported cross-bank binding.

            MergeAnimationProbes(probes);
            UpdateStatus(boneCount);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (IsCurrentOperation(entry, expectedTargetRig, cts, generation))
            {
                LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.DiscoveryFailed", ex.Message);
            }

            return false;
        }
        finally
        {
            CompleteOperation(cts);
        }
    }

    /// <summary>Retains the selected character before opening the folder picker or reading animation companions.</summary>
    /// <returns>Completion after selection, discovery and release of the captured source lease.</returns>
    public Task AddFolderAsync()
    {
        var character = Character;
        return character == null || IsEmbeddedOnly(character)
            ? Task.CompletedTask
            : RunSourceReadAsync(character, () => AddFolderCoreAsync(character));
    }

    /// <summary>Adds a selected folder only while its captured character and source generation remain current.</summary>
    /// <param name="character">The character retained before picker presentation.</param>
    private async Task AddFolderCoreAsync(MeshFileEntry character)
    {
        var window = WindowServices;
        var expectedTargetRig = character.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation(character);
        var token = cts.Token;
        var boneCount = EffectiveAnimationBoneCount;
        var isPsx = character.IsPsx;
        var characterSource = character.Source;
        try
        {
            var path = await window.PickFolderAsync();
            if (path == null || !IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                return;
            }
            var probes = await Task.Run(() => AnimationDiscovery.FindInDirectory(
                path,
                boneCount,
                token,
                includePsxAnimationBanks: isPsx,
                targetCharacterSource: isPsx ? characterSource : null), token);
            if (!IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                return;
            }

            MergeAnimationProbes(probes);
            UpdateStatus(boneCount);
        }
        catch (OperationCanceledException)
        {
            // Expected when the character or animation rig changes.
        }
        catch (Exception ex)
        {
            if (IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.FolderScanFailed", ex.Message);
            }
        }
        finally
        {
            CompleteOperation(cts);
        }
    }

    /// <summary>Retains the selected character before choosing and scanning an external animation archive.</summary>
    /// <returns>Completion after catalog publication or disposal and release of the captured character source.</returns>
    public Task AddArchiveAsync()
    {
        var character = Character;
        return character == null || IsEmbeddedOnly(character)
            ? Task.CompletedTask
            : RunSourceReadAsync(character, () => AddArchiveCoreAsync(character));
    }

    /// <summary>Publishes external probes only for the character captured before the picker opened.</summary>
    /// <param name="character">The retained character whose source may supply compatibility metadata.</param>
    private async Task AddArchiveCoreAsync(MeshFileEntry character)
    {
        var window = WindowServices;
        var expectedTargetRig = character.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation(character);
        var token = cts.Token;
        var boneCount = EffectiveAnimationBoneCount;
        var isPsx = character.IsPsx;
        var characterSource = character.Source;
        var targetCharacterSource = isPsx ? characterSource : null;
        ArchiveAnimationCatalog? catalog = null;
        try
        {
            var path = await window.PickFileAsync(ArchiveSourceRigCatalog.PickerExtensions);
            if (path == null || !IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                return;
            }
            // Retain the owner before discovery, including failed or canceled scans.
            catalog = new ArchiveAnimationCatalog();
            await catalog.LoadAsync(
                path,
                boneCount,
                includePsxAnimationBanks: isPsx,
                targetCharacterSource: targetCharacterSource,
                cancellationToken: token);
            if (!IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                return;
            }

            var added = MergeAnimationProbes(catalog.Probes, catalog);
            if (added > 0)
            {
                _archiveCatalogs.Add(catalog);
                catalog = null;
            }

            UpdateStatus(boneCount);
        }
        catch (OperationCanceledException)
        {
            // Expected when the character or animation rig changes.
        }
        catch (Exception ex)
        {
            if (IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.ArchiveScanFailed", ex.Message);
            }
        }
        finally
        {
            // Empty, duplicate-only, cancelled, failed, and superseded catalogs
            // have no retained probes and must release their archive handles now.
            try
            {
                if (catalog is not null)
                {
                    await RetireArchiveCatalogAsync(catalog);
                }
            }
            finally { CompleteOperation(cts); }
        }
    }

    /// <summary>
    ///     Transactionally validates and installs the skeleton that authored
    ///     selected SKA tracks. A failed or superseded load keeps the old rig.
    /// </summary>
    public Task<bool> TrySetSourceRigAsync(
        AssetSource source,
        Func<bool>? remainsSelected = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return TryAcquireSourceRigAsync(
            async (validateSourceAsync, token) =>
                (SkaAnimationSourceRig?)await validateSourceAsync(source, token),
            remainsSelected);
    }

    /// <summary>
    ///     Runs source acquisition, parsing, and target-map validation under one
    ///     panel-owned operation. Archive callers keep their catalog alive while
    ///     awaiting <paramref name="acquireValidatedRigAsync" /> and invoke the
    ///     supplied validator before releasing its backend handles.
    /// </summary>
    /// <param name="acquireValidatedRigAsync">The existing picker and validation operation retaining its source catalog.</param>
    /// <param name="remainsSelected">The existing selection guard evaluated before admission and publication.</param>
    /// <param name="declinedStatus">Optional unchanged raw hint published only for the current declined acquisition.</param>
    /// <returns>True after installing a compatible rig for the still-current character.</returns>
    public Task<bool> TryAcquireSourceRigAsync(
        Func<
            Func<AssetSource, CancellationToken, Task<SkaAnimationSourceRig>>,
            CancellationToken,
            Task<SkaAnimationSourceRig?>> acquireValidatedRigAsync,
        Func<bool>? remainsSelected = null,
        Func<string?>? declinedStatus = null)
        => TryAcquireSourceRigDisplayAsync(acquireValidatedRigAsync, remainsSelected, declinedStatus, null);

    /// <summary>Runs the unchanged rig acquisition with an immutable, live-localized declined-selection hint.</summary>
    /// <param name="acquireValidatedRigAsync">The existing picker and validation operation retaining its source catalog.</param>
    /// <param name="remainsSelected">The existing selection guard evaluated before admission and publication.</param>
    /// <param name="declinedStatus">The captured display expression supplied only for the current declined acquisition.</param>
    /// <returns>True after installing a compatible rig for the still-current character.</returns>
    /// <exception cref="ArgumentNullException">The acquisition operation is null.</exception>
    public Task<bool> TryAcquireSourceRigLocalizedAsync(
        Func<
            Func<AssetSource, CancellationToken, Task<SkaAnimationSourceRig>>,
            CancellationToken,
            Task<SkaAnimationSourceRig?>> acquireValidatedRigAsync,
        Func<bool>? remainsSelected = null,
        Func<DocumentText?>? declinedStatus = null)
        => TryAcquireSourceRigDisplayAsync(acquireValidatedRigAsync, remainsSelected, null, declinedStatus);

    /// <summary>Shares the existing source admission and operation guards between raw and retained display hints.</summary>
    /// <param name="acquireValidatedRigAsync">The original acquisition and validation operation.</param>
    /// <param name="remainsSelected">The unchanged selection guard.</param>
    /// <param name="declinedStatus">The optional legacy raw hint.</param>
    /// <param name="localizedDeclinedStatus">The optional immutable display hint.</param>
    /// <returns>The same admitted rig operation, or false when the character cannot admit it.</returns>
    /// <exception cref="ArgumentNullException">The acquisition operation is null.</exception>
    private Task<bool> TryAcquireSourceRigDisplayAsync(
        Func<Func<AssetSource, CancellationToken, Task<SkaAnimationSourceRig>>,
            CancellationToken, Task<SkaAnimationSourceRig?>> acquireValidatedRigAsync,
        Func<bool>? remainsSelected,
        Func<string?>? declinedStatus,
        Func<DocumentText?>? localizedDeclinedStatus)
    {
        ArgumentNullException.ThrowIfNull(acquireValidatedRigAsync);
        var character = Character;
        if (character == null || !character.SupportsAnimationSourceRig
                              || remainsSelected?.Invoke() == false)
        {
            return Task.FromResult(false);
        }

        return RunSourceReadAsync(character, () => TryAcquireSourceRigCoreAsync(
            character, acquireValidatedRigAsync, remainsSelected, declinedStatus, localizedDeclinedStatus));
    }

    /// <summary>Validates a chosen rig without releasing the target character's source during picker or worker activity.</summary>
    /// <param name="character">The captured target character.</param>
    /// <param name="acquireValidatedRigAsync">Owns its external rig inputs until the supplied validator has completed.</param>
    /// <param name="remainsSelected">Optional application selection guard evaluated before publishing.</param>
    /// <param name="declinedStatus">Optional selection hint published only while the exact acquisition is current.</param>
    /// <param name="localizedDeclinedStatus">Optional immutable display hint published under the same current-acquisition guard.</param>
    /// <returns>True after installing a compatible rig for the still-current character.</returns>
    private async Task<bool> TryAcquireSourceRigCoreAsync(
        MeshFileEntry character,
        Func<Func<AssetSource, CancellationToken, Task<SkaAnimationSourceRig>>,
            CancellationToken, Task<SkaAnimationSourceRig?>> acquireValidatedRigAsync,
        Func<bool>? remainsSelected,
        Func<string?>? declinedStatus,
        Func<DocumentText?>? localizedDeclinedStatus)
    {
        var expectedTargetRig = character.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation(character);
        var token = cts.Token;
        LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.ChoosingSourceRig");

        try
        {
            Task<SkaAnimationSourceRig> ValidateSourceAsync(
                AssetSource source,
                CancellationToken validationToken) =>
                Task.Run(
                    () => LoadAndValidateSourceRig(character, expectedTargetRig, source),
                    validationToken);

            var rig = await acquireValidatedRigAsync(ValidateSourceAsync, token);

            if (!IsCurrentOperation(character, expectedTargetRig, cts, generation)
                || remainsSelected?.Invoke() == false)
            {
                return false;
            }

            // Picker cancellation is not a state change. Restore status from the
            // durable rig/probe state and leave all selections untouched.
            if (rig == null)
            {
                if (localizedDeclinedStatus?.Invoke() is { } displayHint)
                {
                    WindowServices.Localization.Bind(statusText, TextBlock.TextProperty, displayHint.Resolve);
                }
                else if (declinedStatus?.Invoke() is { } selectionHint)
                {
                    LiveText.SetValue(statusText, TextBlock.TextProperty, selectionHint);
                }
                else
                {
                    UpdateStatus(EffectiveAnimationBoneCount);
                }
                return false;
            }

            SourceRig = rig;
            ReclassifyProbes(rig.BoneCount);
            var displayName = rig.SourceDisplayName.Contains("::", StringComparison.Ordinal)
                ? rig.SourceDisplayName
                : Path.GetFileName(rig.SourceDisplayName);
            LiveText.Bind(sourceRigText, TextBlock.TextProperty,
                "AnimationPanel.SourceRigSelected", displayName, rig.BoneCount);
            ToolTipService.SetToolTip(sourceRigText, rig.SourceDisplayName);
            RebuildList(preserveChecked: false);
            UpdateStatus(rig.BoneCount);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (IsCurrentOperation(character, expectedTargetRig, cts, generation))
            {
                LiveText.Bind(statusText, TextBlock.TextProperty, "AnimationPanel.SourceRigRejected", ex.Message);
            }

            return false;
        }
        finally
        {
            CompleteOperation(cts);
        }
    }

    private static SkaAnimationSourceRig LoadAndValidateSourceRig(
        MeshFileEntry character,
        XbxSkeletonSelection? expectedTargetRig,
        AssetSource source)
    {
        var parsedRig = SkaAnimationSourceRig.Load(source);
        var targetDomain = SkaCharacterAnimationPolicy.ResolveExactXbxTarget(
            character.IsThawXenSkin,
            character.IsLaterXenSkin,
            character.IsLaterPs3Skin,
            expectedTargetRig?.SourceEntryName,
            expectedTargetRig?.IsExactThawXen == true,
            expectedTargetRig?.IsExactLaterXen == true,
            expectedTargetRig?.IsExactLaterPs3 == true);
        Ps2Skeleton? target;
        if (targetDomain != SkaCharacterAnimationTargetDomain.None)
        {
            target = expectedTargetRig!.Skeleton;
        }
        else
        {
            var stem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
            target = character.IsPs2Scene
                ? MeshConverterTabFileConverter.TryLoadPs2Skeleton(character, stem)
                : null;
        }

        if (target == null)
        {
            throw new InvalidDataException(
                "The selected character's target skeleton could not be resolved.");
        }

        if (!SkaCharacterAnimationPolicy.HasCompatibleExactLaterSourceRig(
                targetDomain, parsedRig))
        {
            var suffix = targetDomain == SkaCharacterAnimationTargetDomain.LaterPs3
                ? ".ske.ps3"
                : ".ske.xen";
            throw new InvalidDataException(
                $"This later native skin requires an exact {suffix} animation source rig.");
        }

        var bindingPlan = SkaAnimationBindingPlan.Create(target, parsedRig);
        if (SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(targetDomain)
            && (bindingPlan.BoneMap is not { } laterBoneMap
                || laterBoneMap.MappedBoneCount != laterBoneMap.SourceBoneCount))
        {
            throw new InvalidDataException(
                "A later native animation source rig must map every QbKey and parent edge "
                + "to the target rig; partial retargeting is not accepted.");
        }

        return parsedRig;
    }

    public bool ClearSourceRig()
    {
        if (Character == null || !Character.SupportsAnimationSourceRig || SourceRig == null)
        {
            return false;
        }

        _stateGeneration++;
        CancelPendingLoad();
        SourceRig = null;
        ReclassifyProbes(Character.SkeletonBoneCount);
        LiveText.Bind(sourceRigText, TextBlock.TextProperty,
            SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(Character.ExactXbxAnimationTarget)
                ? "AnimationPanel.SourceRigRequired"
                : "UI.AnimationRigCharacterSkeleton");
        ToolTipService.SetToolTip(sourceRigText, null);
        ApplyOperationControlState(operationActive: false);
        RebuildList(preserveChecked: false);
        UpdateStatus(Character.SkeletonBoneCount);
        return true;
    }

    public void SetAllChecked(bool isChecked)
    {
        if (UsesActiveClipExport)
        {
            return;
        }

        foreach (var anim in Animations)
        {
            if (anim.MatchesSkeleton)
            {
                anim.IsChecked = isChecked;
            }
        }
    }

    /// <summary>
    ///     Re-applies the show-all / single-pose filters to the already-
    ///     discovered set. No-op before a character is selected so the initial
    ///     filter-combo selection can't clobber the "select a character" status.
    /// </summary>
    public void RefreshFilter()
    {
        if (Character == null)
        {
            return;
        }

        if (UsesActiveClipExport)
        {
            RefreshExportActions();
            return;
        }

        RebuildList();
        UpdateStatus(EffectiveAnimationBoneCount);
    }

    public IReadOnlyList<AnimationProbe> CheckedMatchingProbes()
    {
        if (!HasRequiredSourceRig)
        {
            return [];
        }

        if (UsesActiveClipExport)
        {
            return ActiveEntry is { MatchesSkeleton: true } active ? [active.Probe] : [];
        }

        return Animations
            .Where(a => a is { IsChecked: true, MatchesSkeleton: true })
            .Select(a => a.Probe)
            .ToList();
    }

    /// <summary>
    ///     Pins the archive catalogs behind the supplied deferred probes. Source
    ///     identity is stable when probes are reclassified for a different rig,
    ///     and one lease per owning catalog is enough for any number of clips.
    /// </summary>
    /// <returns>An async lease set whose complete cleanup is included in panel shutdown.</returns>
    public async ValueTask<AnimationSourceLeaseSet> AcquireSourceLeasesAsync(IEnumerable<AnimationProbe> probes)
    {
        ArgumentNullException.ThrowIfNull(probes);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var owners = new HashSet<ArchiveAnimationCatalog>(ReferenceEqualityComparer.Instance);
        foreach (var probe in probes)
        {
            if (_archiveProbeOwners.TryGetValue(probe.Source, out var owner))
            {
                owners.Add(owner);
            }
        }

        var leases = new List<IAsyncDisposable>(owners.Count);
        try
        {
            foreach (var owner in owners)
            {
                leases.Add(owner.AcquireLease());
            }

        }
        catch (Exception acquisitionError)
        {
            var partial = TrackAnimationLeases(leases);
            try { await partial.DisposeAsync(); }
            catch (Exception cleanupError) { throw new AggregateException(acquisitionError, cleanupError); }
            throw;
        }
        return TrackAnimationLeases(leases);
    }

    /// <summary>Tracks the entire caller-side release and retains a failed Shared owner for shutdown retry.</summary>
    /// <param name="leases">Already acquired catalog references; ownership transfers without yielding.</param>
    /// <returns>The asynchronous cleanup handle for the preview or export caller.</returns>
    private AnimationSourceLeaseSet TrackAnimationLeases(List<IAsyncDisposable> leases)
    {
        AnimationSourceLeaseSet? set = null;
        set = new AnimationSourceLeaseSet([.. leases.AsEnumerable().Reverse()], (owner, error) =>
        {
            lock (_animationLeaseGate)
            {
                if (error is not null) { _failedAnimationLeases.Add(owner); }
                else { _failedAnimationLeases.Remove(owner); }
                _animationLeaseReads.Remove(set!.Completion);
            }
        });
        lock (_animationLeaseGate) { _animationLeaseReads.Add(set.Completion); }
        return set;
    }

    private int MergeAnimationProbes(
        IEnumerable<AnimationProbe> probes,
        ArchiveAnimationCatalog? archiveOwner = null)
    {
        // Accumulate against everything seen (not just the visible rows) so
        // re-scans and filter toggles don't double-list.
        var seen = _allProbes
            .Select(p => p.Source.DisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var probe in probes.Where(probe => seen.Add(probe.Source.DisplayName)))
        {
            _allProbes.Add(probe);
            if (archiveOwner != null)
            {
                _archiveProbeOwners[probe.Source] = archiveOwner;
            }

            added++;
        }

        RebuildList();
        return added;
    }

    /// <summary>Detaches published probes immediately and starts observed retirement without blocking the UI.</summary>
    private void RetireArchiveCatalogs()
    {
        _archiveProbeOwners.Clear();
        var catalogs = _archiveCatalogs.ToArray();
        _archiveCatalogs.Clear();
        foreach (var catalog in catalogs)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _catalogRetirements.Add(completion.Task);
            _ = CompleteCatalogRetirementAsync(catalog, completion);
        }
    }

    /// <summary>Retains failed catalog cleanup before allowing reset or shutdown to continue.</summary>
    /// <param name="catalog">A catalog whose scanner has finished; outstanding deferred reads retain its leases.</param>
    /// <returns>Completion after one cleanup attempt; failures remain owned and are traced.</returns>
    private async Task RetireArchiveCatalogAsync(ArchiveAnimationCatalog catalog)
    {
        try { await catalog.DisposeAsync(); _failedArchiveCatalogs.Remove(catalog); }
        catch (Exception error)
        {
            _failedArchiveCatalogs.Add(catalog);
            System.Diagnostics.Trace.TraceError("Animation archive retirement failed: {0}", error);
        }
    }

    /// <summary>Tracks reset cleanup through completion so final panel retirement can retry failed owners.</summary>
    /// <param name="catalog">The detached published catalog.</param>
    /// <param name="completion">The already registered retirement marker.</param>
    /// <returns>Completion after the catalog has either retired or been retained for retry.</returns>
    private async Task CompleteCatalogRetirementAsync(ArchiveAnimationCatalog catalog, TaskCompletionSource completion)
    {
        try { await RetireArchiveCatalogAsync(catalog); }
        finally
        {
            _catalogRetirements.Remove(completion.Task);
            completion.TrySetResult();
        }
    }

    private void RebuildList(bool preserveChecked = true)
    {
        var showAll = showAllCheckBox.IsChecked == true;
        var hidePoses = HideSinglePoses;
        var previouslyChecked = preserveChecked
            ? Animations
                .Where(a => a.IsChecked)
                .Select(a => a.Probe.Source.DisplayName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];

        Animations.Clear();
        foreach (var probe in _allProbes
                     .Where(p => showAll || p.MatchesSkeleton)
                     .Where(p => !hidePoses || !p.IsSinglePose)
                     .OrderBy(p => p.MatchesSkeleton ? 0 : 1)
                     .ThenBy(p => p.DisplayName, NaturalStringComparer.OrdinalIgnoreCase))
        {
            Animations.Add(new AnimationListEntry
            {
                Probe = probe,
                ExportActiveClipOnly = UsesActiveClipExport,
                IsChecked = previouslyChecked.Contains(probe.Source.DisplayName)
            });
        }

        RefreshExportActions();
    }

    internal void RefreshActiveClipExportActions()
    {
        if (UsesActiveClipExport)
        {
            RefreshExportActions();
        }
    }

    private void RefreshExportActions()
    {
        var hasMatching = UsesActiveClipExport
            ? ActiveEntry is { MatchesSkeleton: true }
            : Animations.Any(a => a.MatchesSkeleton);
        exportGlbButton.IsEnabled = hasMatching && HasRequiredSourceRig;
        exportBlendButton.IsEnabled = hasMatching && HasRequiredSourceRig
                                                  && blendExportAvailable();
    }

    /// <summary>Captures the current animation counts for live display without rerunning discovery or changing selection.</summary>
    /// <param name="boneCount">The current effective animation rig's declared bone count.</param>
    private void UpdateStatus(int? boneCount)
    {
        var hiddenMismatches = _allProbes.Count(p => !p.MatchesSkeleton);
        var showAll = showAllCheckBox.IsChecked == true;

        if (_allProbes.Count == 0)
        {
            LiveText.Bind(statusText, TextBlock.TextProperty, Character switch
            {
                { IsN64Model: true } => "AnimationPanel.NoEmbeddedN64Clips",
                { IsGbaModel: true } => "AnimationPanel.NoGbaClips",
                _ => "AnimationPanel.NoDiscoveredClips"
            });
            return;
        }

        var matching = _allProbes.Count - hiddenMismatches;
        var text = DocumentText.Resource("AnimationPanel.FoundMatching", matching);
        if (hiddenMismatches > 0)
        {
            text = DocumentText.Resource(
                showAll
                    ? "AnimationPanel.MismatchesShown"
                    : "AnimationPanel.MismatchesHidden",
                text, hiddenMismatches);
        }

        if (HideSinglePoses)
        {
            var hiddenPoses = _allProbes.Count(p =>
                p.IsSinglePose && (showAll || p.MatchesSkeleton));
            if (hiddenPoses > 0)
            {
                text = DocumentText.Resource(
                    "AnimationPanel.SinglePosesHidden", text, hiddenPoses);
            }
        }

        if (SourceRig != null && Character?.SkeletonBoneCount is { } targetBoneCount)
        {
            text = DocumentText.Resource(
                "AnimationPanel.SourceRigBoneCounts", text, boneCount, targetBoneCount);
        }
        else if (boneCount.HasValue)
        {
            text = DocumentText.Resource("AnimationPanel.SkeletonBoneCount", text, boneCount);
        }

        WindowServices.Localization.Bind(statusText, TextBlock.TextProperty, text.Resolve);
    }

    private void ReclassifyProbes(int? expectedBoneCount)
    {
        for (var index = 0; index < _allProbes.Count; index++)
        {
            _allProbes[index] = _allProbes[index].WithExpectedBoneCount(expectedBoneCount);
        }
    }

    /// <summary>Lets the containing pane reuse this input-retention owner without depending on panel character state.</summary>
    /// <param name="entry">The exact model or character row whose source must survive the complete callback.</param>
    /// <param name="operation">The existing pane operation, including its picker and preview continuation.</param>
    /// <param name="remainsCurrent">The pane's request guard for cleanup-failure publication.</param>
    /// <param name="reportFailure">Optional pane-specific failure presentation; throwing reporters are observed.</param>
    /// <returns>Completion after callback work and input release, with failed leases retained for shutdown retry.</returns>
    internal Task<bool> RunRetainedInputAsync(MeshFileEntry entry, Func<Task> operation,
        Func<bool> remainsCurrent, Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(remainsCurrent);
        return RunSourceReadAsync(entry, async () => { await operation(); return true; },
            remainsCurrent, reportFailure);
    }

    /// <summary>Retains the character source before any asynchronous picker or worker can yield.</summary>
    /// <param name="character">The exact row whose source and companions the operation may read.</param>
    /// <param name="readAsync">The existing operation, invoked synchronously after ownership is acquired.</param>
    /// <returns>Completion after the operation and its source retirement attempt.</returns>
    private Task<bool> RunSourceReadAsync(MeshFileEntry character, Func<Task> readAsync) =>
        RunSourceReadAsync(character, async () => { await readAsync(); return true; });

    /// <summary>Admits one character-dependent read and exposes its complete lifetime to shutdown.</summary>
    /// <param name="character">The exact source owner captured before any asynchronous work.</param>
    /// <param name="readAsync">An existing guarded operation returning whether its result was accepted.</param>
    /// <param name="remainsCurrent">Optional pane request authority used when presenting cleanup failures.</param>
    /// <param name="reportFailure">Optional pane-specific failure presentation, independent of panel character state.</param>
    /// <returns>False after retirement or a reported operation/cleanup failure; otherwise the accepted result.</returns>
    private Task<bool> RunSourceReadAsync(MeshFileEntry character, Func<Task<bool>> readAsync,
        Func<bool>? remainsCurrent = null, Action<Exception>? reportFailure = null)
    {
        if (_disposed)
        {
            return Task.FromResult(false);
        }
        MediaInputLease? lease;
        try { lease = character.SourceLifetime?.AcquireLease(); }
        catch (OperationCanceledException) { return Task.FromResult(false); }
        catch (ObjectDisposedException) { return Task.FromResult(false); }
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _sourceReads.Add(completion.Task);
        _ = CompleteSourceReadAsync(character, readAsync, lease, completion, remainsCurrent, reportFailure);
        return completion.Task;
    }

    /// <summary>Releases captured inputs only after the existing worker or picker has finished.</summary>
    /// <param name="character">The original character used to guard any cleanup-error presentation.</param>
    /// <param name="readAsync">The admitted operation; its own state guards govern result publication.</param>
    /// <param name="lease">The exact retained character source, if this row came from Explore.</param>
    /// <param name="completion">The tracked marker completed after release or reporting a retained cleanup failure.</param>
    /// <param name="remainsCurrent">Optional pane request authority checked before failure presentation.</param>
    /// <param name="reportFailure">Optional pane-specific failure presentation, observed without losing marker settlement.</param>
    private async Task CompleteSourceReadAsync(MeshFileEntry character, Func<Task<bool>> readAsync,
        MediaInputLease? lease, TaskCompletionSource<bool> completion,
        Func<bool>? remainsCurrent, Action<Exception>? reportFailure)
    {
        var accepted = false;
        var generation = _stateGeneration;
        Exception? failure = null;
        try
        {
            var read = readAsync();
            generation = _stateGeneration;
            accepted = await read;
        }
        catch (Exception error) { failure = error; }
        if (lease != null)
        {
            try { await lease.DisposeAsync(); }
            catch (Exception error)
            {
                _failedSourceLeases.Add(lease);
                failure = failure == null ? error : new AggregateException(failure, error);
            }
        }
        if (failure != null)
        {
            accepted = false;
            System.Diagnostics.Trace.TraceError("Animation source operation failed: {0}", failure);
            try
            {
                if (!_disposed && character.SourceLifetime?.Snapshot.CancellationToken.IsCancellationRequested != true
                    && remainsCurrent?.Invoke() != false)
                {
                    if (reportFailure is not null)
                    {
                        reportFailure(failure);
                    }
                    else if (_stateGeneration == generation && ReferenceEquals(Character, character))
                    {
                        LiveText.Bind(statusText, TextBlock.TextProperty,
                            "AnimationPanel.SourceOperationFailed", failure.Message);
                    }
                }
            }
            catch (Exception displayError)
            {
                System.Diagnostics.Trace.TraceError("Animation failure presentation failed: {0}", displayError);
            }
        }
        _sourceReads.Remove(completion.Task);
        completion.TrySetResult(accepted);
    }

    /// <summary>Supersedes the previous read and links browsing work to its exact source generation.</summary>
    /// <param name="character">The captured character whose cancellation token governs this operation.</param>
    /// <returns>The operation cancellation owner and publication generation.</returns>
    private (CancellationTokenSource Cts, long Generation) BeginStateOperation(MeshFileEntry character)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stateGeneration++;
        CancelPendingLoad();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(
            character.SourceLifetime?.Snapshot.CancellationToken ?? CancellationToken.None);
        _loadCts = cts;
        ApplyOperationControlState(operationActive: true);
        return (cts, _stateGeneration);
    }

    private bool IsCurrentOperation(
        MeshFileEntry character,
        XbxSkeletonSelection? expectedTargetRig,
        CancellationTokenSource cts,
        long generation) =>
        !_disposed
        && !cts.IsCancellationRequested
        && character.SourceLifetime?.Snapshot.CancellationToken.IsCancellationRequested != true
        && ReferenceEquals(Character, character)
        && ReferenceEquals(character.XbxSkeletonSelection, expectedTargetRig)
        && ReferenceEquals(_loadCts, cts)
        && _stateGeneration == generation;

    private void CompleteOperation(CancellationTokenSource cts)
    {
        var wasCurrent = ReferenceEquals(_loadCts, cts);
        if (wasCurrent)
        {
            _loadCts = null;
        }

        cts.Dispose();
        if (wasCurrent && !_disposed)
        {
            ApplyOperationControlState(operationActive: false);
        }
    }

    private void CancelPendingLoad()
    {
        var cts = _loadCts;
        _loadCts = null;
        if (cts == null)
        {
            return;
        }

        cts.Cancel();
    }

    /// <summary>
    ///     Characters whose clips live only inside their own source, so an
    ///     external animation folder or archive can never apply to them.
    /// </summary>
    // A DS model's clips are container files the loader names from the model's own
    // two ids, so like the N64 and GBA routes there is no external bank to add.
    private static bool IsEmbeddedOnly(MeshFileEntry character)
        => character.IsN64Model || character.IsHandheldMorphCharacter || character.IsNdsGeometry || character.HasIndexedNdsSkaterClips
           || character.HasAuthoredPspCutAnimationRig || character.HasThps4PcShopClips;

    private void ApplyOperationControlState(bool operationActive)
    {
        var state = AnimationPanelOperationControlState.Create(
            _characterReady,
            Character != null && IsEmbeddedOnly(Character),
            Character?.SupportsAnimationSourceRig == true,
            Character?.SkeletonBoneCount.HasValue == true,
            SourceRig != null,
            operationActive);
        addFolderButton.IsEnabled = state.AddExternalSourcesEnabled;
        addArchiveButton.IsEnabled = state.AddExternalSourcesEnabled;
        chooseSourceRigButton.IsEnabled = state.ChooseSourceRigEnabled;
        chooseArchiveSourceRigButton.IsEnabled = state.ChooseArchiveSourceRigEnabled;
        clearSourceRigButton.IsEnabled = state.ClearSourceRigEnabled;
        var bulkVisibility = UsesActiveClipExport
            ? Visibility.Collapsed
            : Visibility.Visible;
        bankControls.Visibility = bulkVisibility;
        showAllCheckBox.Visibility = bulkVisibility;
        oneShotCheckBox.Visibility = bulkVisibility;
    }

}
