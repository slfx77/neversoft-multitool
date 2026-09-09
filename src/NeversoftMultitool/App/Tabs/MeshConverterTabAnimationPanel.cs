using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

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
    CheckBox showAllCheckBox,
    ComboBox filterCombo,
    Func<bool> blendExportAvailable) : IDisposable
{
    private readonly List<AnimationProbe> _allProbes = [];
    private readonly List<ArchiveAnimationCatalog> _archiveCatalogs = [];

    private readonly Dictionary<AssetSource, ArchiveAnimationCatalog> _archiveProbeOwners =
        new(ReferenceEqualityComparer.Instance);

    private bool _characterReady;
    private CancellationTokenSource? _loadCts;
    private long _stateGeneration;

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

    /// <summary>The animation to auto-preview after discovery, or null.</summary>
    public AnimationListEntry? FirstMatch =>
        HasRequiredSourceRig
            ? Animations.FirstOrDefault(a => a.MatchesSkeleton)
            : null;

    public AnimationListEntry? ActiveEntry => Animations.FirstOrDefault(a => a.IsActive);

    /// <summary>Filter combo index 1 = hide single-frame pose slots.</summary>
    private bool HideSinglePoses => filterCombo.SelectedIndex == 1;

    public void Dispose()
    {
        _stateGeneration++;
        CancelPendingLoad();
        DisposeArchiveCatalogs();
    }

    public void Reset(string status)
    {
        _stateGeneration++;
        CancelPendingLoad();
        Character = null;
        SourceRig = null;
        _characterReady = false;
        DisposeArchiveCatalogs();
        _allProbes.Clear();
        Animations.Clear();
        statusText.Text = status;
        sourceRigControls.Visibility = Visibility.Collapsed;
        sourceRigText.Text = "Animation rig: character skeleton";
        ToolTipService.SetToolTip(sourceRigText, null);
        ApplyOperationControlState(operationActive: false);
        exportGlbButton.IsEnabled = false;
        exportBlendButton.IsEnabled = false;
    }

    /// <summary>
    ///     Resolves the skeleton and discovers animations for a character.
    ///     Returns true when discovery completed (not cancelled/superseded).
    /// </summary>
    public async Task<bool> LoadForCharacterAsync(MeshFileEntry entry)
    {
        var expectedTargetRig = entry.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation();
        Character = entry;
        SourceRig = null;
        _characterReady = false;
        DisposeArchiveCatalogs();
        _allProbes.Clear();
        Animations.Clear();
        exportGlbButton.IsEnabled = false;
        exportBlendButton.IsEnabled = false;
        sourceRigControls.Visibility = entry.SupportsAnimationSourceRig
            ? Visibility.Visible
            : Visibility.Collapsed;
        sourceRigText.Text = SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(
            entry.ExactXbxAnimationTarget)
            ? "Animation rig: exact platform source rig required"
            : "Animation rig: character skeleton";
        ToolTipService.SetToolTip(sourceRigText, null);
        ApplyOperationControlState(operationActive: true);
        statusText.Text = "Resolving skeleton…";
        var token = cts.Token;

        try
        {
            var (boneCount, probes) = await Task.Run(() =>
            {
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
                statusText.Text = $"Discovery failed: {ex.Message}";
            }

            return false;
        }
        finally
        {
            CompleteOperation(cts);
        }
    }

    public async Task AddFolderAsync()
    {
        var character = Character;
        if (character == null)
        {
            return;
        }

        if (IsEmbeddedOnly(character))
        {
            return;
        }

        var expectedTargetRig = character.XbxSkeletonSelection;
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path == null || !ReferenceEquals(Character, character)
                         || !ReferenceEquals(character.XbxSkeletonSelection, expectedTargetRig))
        {
            return;
        }

        var (cts, generation) = BeginStateOperation();
        var token = cts.Token;
        var boneCount = EffectiveAnimationBoneCount;
        var isPsx = character.IsPsx;
        var characterSource = character.Source;
        try
        {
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
                statusText.Text = $"Animation folder scan failed: {ex.Message}";
            }
        }
        finally
        {
            CompleteOperation(cts);
        }
    }

    public async Task AddArchiveAsync()
    {
        var character = Character;
        if (character == null)
        {
            return;
        }

        if (IsEmbeddedOnly(character))
        {
            return;
        }

        var expectedTargetRig = character.XbxSkeletonSelection;
        var path = await FilePickerHelper.PickFileAsync(ArchiveSourceRigCatalog.PickerExtensions);
        if (path == null || !ReferenceEquals(Character, character)
                         || !ReferenceEquals(character.XbxSkeletonSelection, expectedTargetRig))
        {
            return;
        }

        var (cts, generation) = BeginStateOperation();
        var token = cts.Token;
        var boneCount = EffectiveAnimationBoneCount;
        var isPsx = character.IsPsx;
        var characterSource = character.Source;
        var targetCharacterSource = isPsx ? characterSource : null;
        ArchiveAnimationCatalog? catalog = null;
        try
        {
            catalog = await Task.Run(() => ArchiveAnimationCatalog.Open(
                path,
                boneCount,
                includePsxAnimationBanks: isPsx,
                targetCharacterSource: targetCharacterSource,
                cancellationToken: token), token);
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
                statusText.Text = $"Animation archive scan failed: {ex.Message}";
            }
        }
        finally
        {
            // Empty, duplicate-only, cancelled, failed, and superseded catalogs
            // have no retained probes and must release their archive handles now.
            catalog?.Dispose();
            CompleteOperation(cts);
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
    public async Task<bool> TryAcquireSourceRigAsync(
        Func<
            Func<AssetSource, CancellationToken, Task<SkaAnimationSourceRig>>,
            CancellationToken,
            Task<SkaAnimationSourceRig?>> acquireValidatedRigAsync,
        Func<bool>? remainsSelected = null)
    {
        ArgumentNullException.ThrowIfNull(acquireValidatedRigAsync);
        var character = Character;
        if (character == null || !character.SupportsAnimationSourceRig
                              || remainsSelected?.Invoke() == false)
        {
            return false;
        }

        var expectedTargetRig = character.XbxSkeletonSelection;
        var (cts, generation) = BeginStateOperation();
        var token = cts.Token;
        statusText.Text = "Choosing animation rig…";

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
                UpdateStatus(EffectiveAnimationBoneCount);
                return false;
            }

            SourceRig = rig;
            ReclassifyProbes(rig.BoneCount);
            var displayName = rig.SourceDisplayName.Contains("::", StringComparison.Ordinal)
                ? rig.SourceDisplayName
                : Path.GetFileName(rig.SourceDisplayName);
            sourceRigText.Text =
                $"Animation rig: {displayName} ({rig.BoneCount} bones)";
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
                statusText.Text = $"Animation rig rejected: {ex.Message}";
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
        sourceRigText.Text = SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(
            Character.ExactXbxAnimationTarget)
            ? "Animation rig: exact platform source rig required"
            : "Animation rig: character skeleton";
        ToolTipService.SetToolTip(sourceRigText, null);
        ApplyOperationControlState(operationActive: false);
        RebuildList(preserveChecked: false);
        UpdateStatus(Character.SkeletonBoneCount);
        return true;
    }

    public void SetAllChecked(bool isChecked)
    {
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

        RebuildList();
        UpdateStatus(EffectiveAnimationBoneCount);
    }

    public IReadOnlyList<AnimationProbe> CheckedMatchingProbes()
    {
        if (!HasRequiredSourceRig)
        {
            return [];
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
    public IDisposable AcquireSourceLeases(IEnumerable<AnimationProbe> probes)
    {
        ArgumentNullException.ThrowIfNull(probes);

        var owners = new HashSet<ArchiveAnimationCatalog>(ReferenceEqualityComparer.Instance);
        foreach (var probe in probes)
        {
            if (_archiveProbeOwners.TryGetValue(probe.Source, out var owner))
            {
                owners.Add(owner);
            }
        }

        var leases = new List<IDisposable>(owners.Count);
        try
        {
            foreach (var owner in owners)
            {
                leases.Add(owner.AcquireLease());
            }

            return new SourceLeaseSet(leases);
        }
        catch
        {
            DisposeLeases(leases);
            throw;
        }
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

    private void DisposeArchiveCatalogs()
    {
        _archiveProbeOwners.Clear();
        foreach (var catalog in _archiveCatalogs)
        {
            catalog.Dispose();
        }

        _archiveCatalogs.Clear();
    }

    private static void DisposeLeases(List<IDisposable> leases)
    {
        for (var index = leases.Count - 1; index >= 0; index--)
        {
            leases[index].Dispose();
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
                IsChecked = previouslyChecked.Contains(probe.Source.DisplayName)
            });
        }

        var hasMatching = Animations.Any(a => a.MatchesSkeleton);
        exportGlbButton.IsEnabled = hasMatching && HasRequiredSourceRig;
        exportBlendButton.IsEnabled = hasMatching && HasRequiredSourceRig
                                                  && blendExportAvailable();
    }

    private void UpdateStatus(int? boneCount)
    {
        var hiddenMismatches = _allProbes.Count(p => !p.MatchesSkeleton);
        var showAll = showAllCheckBox.IsChecked == true;

        if (_allProbes.Count == 0)
        {
            statusText.Text = Character switch
            {
                { IsN64Model: true } =>
                    "No eligible embedded N64 animation clips found. External banks and "
                    + "shells with ambiguous matrix addressing are not supported.",
                { IsGbaModel: true } =>
                    "No GBA animation clips found. The character's companion ROM "
                    + "(rom.gbarom) must sit beside it and carry the skater model.",
                _ => "No animations auto-discovered. Use Add folder… / Add archive… to broaden the search."
            };
            return;
        }

        var matching = _allProbes.Count - hiddenMismatches;
        var text = $"Found {matching} matching animation(s)";
        if (hiddenMismatches > 0)
        {
            text += showAll
                ? $" ({hiddenMismatches} mismatched shown grayed)"
                : $" ({hiddenMismatches} hidden: bone-count mismatch)";
        }

        if (HideSinglePoses)
        {
            var hiddenPoses = _allProbes.Count(p =>
                p.IsSinglePose && (showAll || p.MatchesSkeleton));
            if (hiddenPoses > 0)
            {
                text += $" ({hiddenPoses} single-frame pose(s) hidden)";
            }
        }

        if (SourceRig != null && Character?.SkeletonBoneCount is { } targetBoneCount)
        {
            text += $" — animation rig has {boneCount} bones; character has {targetBoneCount} bones";
        }
        else if (boneCount.HasValue)
        {
            text += $" — skeleton has {boneCount} bones";
        }

        statusText.Text = text;
    }

    private void ReclassifyProbes(int? expectedBoneCount)
    {
        for (var index = 0; index < _allProbes.Count; index++)
        {
            _allProbes[index] = _allProbes[index].WithExpectedBoneCount(expectedBoneCount);
        }
    }

    private (CancellationTokenSource Cts, long Generation) BeginStateOperation()
    {
        _stateGeneration++;
        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        ApplyOperationControlState(operationActive: true);
        return (cts, _stateGeneration);
    }

    private bool IsCurrentOperation(
        MeshFileEntry character,
        XbxSkeletonSelection? expectedTargetRig,
        CancellationTokenSource cts,
        long generation) =>
        !cts.IsCancellationRequested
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
        if (wasCurrent)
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
        => character.IsN64Model || character.IsGbaModel || character.IsNdsGeometry
           || character.HasAuthoredPspCutAnimationRig;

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
    }

    private sealed class SourceLeaseSet(List<IDisposable> leases) : IDisposable
    {
        private List<IDisposable>? _leases = leases;

        public void Dispose()
        {
            var owned = Interlocked.Exchange(ref _leases, null);
            if (owned != null)
            {
                DisposeLeases(owned);
            }
        }
    }
}
