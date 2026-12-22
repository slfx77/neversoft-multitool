using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Workflows;
using Windows.ApplicationModel.DataTransfer;

namespace NeversoftMultitool;

/// <summary>Adapts game-specific previews to Shared's bounded worker and native scene presenter.</summary>
/// <remarks>Preparation, fallback and lazy GLB encoding share one slot. The window retains graphics through retirement.</remarks>
internal sealed class MeshConverterTabPreview : IDisposable, IAsyncDisposable
{
    private readonly ModelViewerControl _viewer;
    private readonly LatestOnlyJob _preparation = new(maximumConcurrency: 1);
    private readonly NativeScenePreview? _nativeHost;
    private readonly ContentControl? _psxAnimationHost;
    private readonly NativeScenePresenter? _native;
    private readonly Ps1OriginalHardwareOptions? _ps1Options;
    private readonly ThawWorldzoneLevelPreview? _thaw;
    private NativeLevelPreview? _world;
    private readonly HashSet<DdmWorldDocumentSource> _worldSources = [];
    private ScopedWindowWorkflowServices? _status;
    private readonly Func<BrowserSnapshot?>? _snapshot;
    private readonly Action<MeshFileEntry>? _navigateSource;
    private readonly HashSet<Task> _retirements = [];
    private readonly HashSet<MediaInputLease> _sourceLeases = [];
    private readonly HashSet<MediaInputOwner> _preparationInputs = [];
    private readonly RetainedAsyncDisposal _sourceCleanup = new();
    private PreviewRequest? _current;
    private string? _previewSourcePath;
    private bool _disposed;
    private bool _active = true;
    private bool _wireframe;
    private bool _nativeRetired;
    private bool _modelPresentation;
    private long _requestGeneration;
    private Task? _shutdown;
    private Task _animationPreparationTail = Task.CompletedTask;

    /// <summary>Preserves the compatibility-only controller used by Levels.</summary>
    public MeshConverterTabPreview(ModelViewerControl viewer)
    {
        _viewer = viewer;
        _viewer.ViewPoseCopied += OnViewPoseCopied;
    }

    /// <summary>Borrows window graphics and services for the retained native model host.</summary>
    /// <param name="viewer">The retained compatibility viewer for unsupported scene capabilities.</param>
    /// <param name="host">The existing native preview control.</param>
    /// <param name="graphics">The window graphics owner, borrowed until native retirement finishes.</param>
    /// <param name="window">The owning window's presentation services.</param>
    /// <param name="snapshot">Returns the pane's current borrowed source generation.</param>
    /// <param name="ps1Options">The controls and settings owned by this preview.</param>
    /// <param name="navigateSource">Optional callback revealing the exact source row after native selection revalidation.</param>
    public MeshConverterTabPreview(ModelViewerControl viewer, NativeScenePreview host,
        Direct3D12Graphics graphics, IWindowWorkflowServices window, Func<BrowserSnapshot?> snapshot,
        Ps1OriginalHardwareOptions ps1Options, Action<MeshFileEntry>? navigateSource = null)
        : this(viewer)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _nativeHost = host;
        _ps1Options = ps1Options;
        _snapshot = snapshot;
        _navigateSource = navigateSource;
        try
        {
            _native = new NativeScenePresenter(host, graphics, window,
                navigateSource: navigateSource is null ? null : NavigateNativeSource);
        }
        catch
        {
            _viewer.ViewPoseCopied -= OnViewPoseCopied;
            throw;
        }
        _native.PresentationFailed += OnNativePresentationFailed;
        host.Visibility = Visibility.Collapsed;
    }

    /// <summary>Composes Shared world rendering in Levels while borrowing the same worker, source and fallback owner.</summary>
    internal MeshConverterTabPreview(ModelViewerControl viewer, NativeScenePreview meshHost, ContentControl host, ContentControl settings,
        Direct3D12Graphics graphics, IWindowWorkflowServices window, Func<BrowserSnapshot?> snapshot,
        Ps1OriginalHardwareOptions ps1Options, Action<MeshFileEntry> navigateSource, ContentControl? psxAnimationHost = null)
        : this(viewer, meshHost, graphics, window, snapshot, ps1Options, navigateSource)
    {
        _psxAnimationHost = psxAnimationHost;
        _thaw = new ThawWorldzoneLevelPreview(host, settings, graphics, window.Localization);
        _thaw.PresentationFailed += OnThawPresentationFailed;
        _thaw.ViewCopied += OnThawViewCopied;
        _world = new NativeLevelPreview(_thaw.PlacedHost, _thaw.PlacedSettings, graphics, window, NavigateWorldSource);
        _world.PresentationFailed += OnWorldPresentationFailed;
        _world.ControlsHelpChanged += OnWorldControlsHelpChanged;
    }

    /// <summary>Adds placed DDM presentation to the existing Models owner before it opens a source.</summary>
    /// <param name="host">The Models viewport slot for the existing placed-scene presenter.</param>
    /// <param name="settings">The Models display-settings slot for shared camera controls.</param>
    /// <param name="graphics">The same borrowed window graphics used by ordinary native models.</param>
    /// <param name="window">The same containing window's services.</param>
    internal void ConfigurePlacedModels(ContentControl host, ContentControl settings,
        Direct3D12Graphics graphics, IWindowWorkflowServices window)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_native is null || _world is not null || _current is not null)
        {
            throw new InvalidOperationException("Placed model presentation must be configured before loading a model.");
        }
        _world = new NativeLevelPreview(host, settings, graphics, window, NavigateWorldSource,
            CameraMotionMode.Orbit);
        _world.PresentationFailed += OnWorldPresentationFailed;
        _world.ControlsHelpChanged += OnWorldControlsHelpChanged;
        _modelPresentation = true;
    }

    /// <summary>Updates the status scope captured by future preview requests without replacing native owners.</summary>
    /// <param name="status">The containing pane's immutable source scope.</param>
    /// <exception cref="ArgumentNullException">The supplied scope is null.</exception>
    /// <exception cref="ObjectDisposedException">Preview retirement has started.</exception>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _status = status;
    }

    /// <summary>
    ///     Whether a native picture drawn without some parts says so in the message beside it; true unless the host turns
    ///     it off, as Levels does (owner rule, December 15: no text about unfinished parts there).
    /// </summary>
    internal bool ListsPartsNotDrawn { get; set; } = true;

    /// <summary>
    ///     Whether the world viewer shows its controls help on the picture; true unless the host shows
    ///     <see cref="WorldControlsHelpText" /> in its own layout, as Levels does under its stage.
    /// </summary>
    internal bool ShowWorldControlsHelp
    {
        get => _world?.ShowControlsHelp ?? true;
        set => _world?.ShowControlsHelp = value;
    }

    /// <summary>The world viewer's controls help for its current camera, or empty without a world viewer.</summary>
    internal string WorldControlsHelpText => _world?.ControlsHelpText ?? string.Empty;

    /// <summary>Raised after <see cref="WorldControlsHelpText" /> changed.</summary>
    internal event EventHandler? WorldControlsHelpChanged;

    /// <summary>Whether the current published preview uses the shared world renderer.</summary>
    internal bool IsWorldPreview => _current is { Published: true, NativeShown: true, IsNativeWorld: true } request && IsCurrent(request);
    internal bool IsNativeMeshPreview => _current is { Published: true, NativeShown: true, IsNativeWorld: false } request && IsCurrent(request);

    private void NotifyPreviewChanged()
    {
        _ps1Options?.SetView(IsNativeMeshPreview && _current?.Result?.UsesSharedPsxPackets == true ? _nativeHost?.View : null);
        PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether the native model host shows why the current row has no picture, in place of a blank viewer.</summary>
    internal bool ShowsNativeMessage => _current is { MessageShown: true } request && IsCurrent(request);
    internal bool FocusThawViewport() => _current is { Published: true, NativeShown: true, ThawShown: true } request &&
        IsCurrent(request) && _thaw?.FocusViewport() == true;

    /// <summary>The presenter owns child visibility while it measures and adopts the prepared view.</summary>
    internal bool IsAdoptingPresentation => _current is { Published: false, Result: not null } request &&
        !request.Finished.Task.IsCompleted && IsCurrent(request);

    /// <summary>Reports current prepared content without requiring a compatibility encoding.</summary>
    public bool HasPreview => _current is { Published: true } request && IsCurrent(request);

    /// <summary>Whether the selected preview retains all choices while only one is visible in the viewport.</summary>
    internal bool RetainsMenuModels(MeshFileEntry entry) =>
        _current is { Published: true, NativeShown: true, Result.SourceDocument: { } source } request &&
        ReferenceEquals(request.Entry, entry) && IsCurrent(request) && ModelVisibilityMembership.HasMemberGroups(source);

    /// <summary>Updates PS1 member groups on the presented scene without restaging the model or its animation.</summary>
    internal bool TryApplyNativeVisibility(MeshFileEntry entry, IReadOnlyDictionary<string, bool> overrides)
    {
        if (!_active || _native is null || _nativeHost is null ||
            _current is not { Published: true, NativeShown: true, IsLevel: false, Result: { } result } request ||
            !ReferenceEquals(request.Entry, entry) || !IsCurrent(request) ||
            result.SharedScene is not { LayerSets.Count: > 0 } scene ||
            result.SourceDocument is not { SourceKind: ModelSourceKind.Psx } source ||
            PsxSceneLayerSets.HasParseOptionGroups(source))
        {
            return false;
        }

        var view = _nativeHost.View;
        var state = view.Snapshot;
        if (state.State != NativeSceneViewState.Presented || !state.IsSourceCurrent ||
            !_native.IsCurrent(result, request.Snapshot, state.RequestIdentity))
        {
            return false;
        }

        var current = view.LayerSetStates;
        if (current.Count != scene.LayerSets.Count)
        {
            return false;
        }

        var effective = ModelVisibilityMembership.ResolveStates(source, overrides);
        foreach (var (id, shown) in current)
        {
            if (effective.TryGetValue(id, out var desired) && desired != shown)
            {
                view.SetLayerSetVisible(id, desired);
            }
        }

        entry.TriangleCount = ModelVisibilityMembership.CountShownTriangles(source, effective);
        return true;
    }

    internal bool ShowsCharacterSelect(MeshFileEntry entry) =>
        _current is { Published: true, NativeShown: true, Result.HasPsxCharacterSelectPose: true } request &&
        ReferenceEquals(request.Entry, entry) && IsCurrent(request);

    /// <summary>Gets the gameplay idle from the currently displayed roster row without rescanning its QB source.</summary>
    internal float? GetGameplayIdleDuration(MeshFileEntry entry) =>
        entry.NamedSkaterId is not null && _current is { Published: true, NativeShown: true, Result.SharedScene: { } scene } request &&
        ReferenceEquals(request.Entry, entry) && IsCurrent(request)
            ? MeshNativeGifRenderer.GetIdleDuration(scene) : null;

    internal bool PlayGameplayIdle(MeshFileEntry entry) =>
        GetGameplayIdleDuration(entry) is { } duration && _nativeHost?.View.Play(0, duration, loop: true) == true;

    /// <summary>Retains one exact ordinary native scene before an independent PNG action opens its destination picker.</summary>
    /// <param name="expectedEntry">The original selected occurrence captured by the export action.</param>
    /// <param name="name">The already captured output name, retained unchanged if browsing later moves elsewhere.</param>
    /// <param name="source">A new owned capture source, or null when the existing compatibility route is required.</param>
    /// <param name="skaterOnly">Restricts a checked batch to its supported native skater profiles.</param>
    /// <returns>True only for the same successfully presented static document, scene and native request.</returns>
    /// <exception cref="ArgumentNullException">The expected entry is null.</exception>
    /// <exception cref="ArgumentException">The captured name is null, empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The exact source scan has not completed.</exception>
    /// <exception cref="ObjectDisposedException">The exact original source has already begun retirement.</exception>
    /// <exception cref="OperationCanceledException">The original source was replaced before its independent lease was acquired.</exception>
    /// <remarks>
    ///     Call on the serialized presentation context before yielding. Capability refusals acquire nothing;
    ///     source-acquisition failures remain observable. The admitted document owns its encoded image and geometry
    ///     arrays, so later preview retirement does not invalidate capture. No native viewport buffers are borrowed.
    /// </remarks>
    internal bool TryAcquireNativePngSource(MeshFileEntry expectedEntry, string name,
        [NotNullWhen(true)] out MeshNativePngCaptureSource? source, bool skaterOnly = false)
    {
        ArgumentNullException.ThrowIfNull(expectedEntry);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        source = null;
        if (!TryGetNativePngState(expectedEntry, out var result, out var state)) return false;
        if (skaterOnly && !expectedEntry.IsThps3Skater && !result.HasRosterPose && result.GbaPortrait is null && result.NdsPortrait is null)
            return false;
        var document = result.SharedScene!;
        source = new MeshNativePngCaptureSource(document, state, name, expectedEntry.SourceLifetime!.AcquireLease,
            result.DrawRouteFactory, colorDomain: result.ColorDomain, animationSource: result.SourceDocument,
            preparedPreview: result)
        {
            LightFromCamera = result.HasRosterPose || DffPs2SkinSceneAdapter.UsesNativeRoute(document),
            GbaPortrait = result.GbaPortrait,
            NdsPortrait = result.NdsPortrait
        };
        return true;
    }

    private bool TryGetNativePngState(MeshFileEntry expectedEntry,
        [NotNullWhen(true)] out MeshPreviewResult? prepared, [NotNullWhen(true)] out SceneCaptureState? captured)
    {
        prepared = null;
        captured = null;
        if (_current is not
            {
                Published: true, NativeShown: true, IsLevel: false, WorldSource: null,
                FallbackTask: null, NativeFailure: null
            } request || !IsCurrent(request) ||
            !ReferenceEquals(request.Entry, expectedEntry) || _native is null || _nativeHost is null ||
            request.Result is not { SharedScene: { } document, NativeWorldCandidate: false } result ||
            expectedEntry.SourceLifetime is null || expectedEntry.IsLevelContent ||
            MeshGuiRenderPolicy.RequiresEntryRebuild(expectedEntry.IsPakWorldzone,
                expectedEntry.HasSupportedLevelObjectCompanion, expectedEntry.SupportsExplicitXbxSkeleton &&
                    !P8SkinSceneAdapter.IsDiffusePreview(document.SourceFormat),
                expectedEntry.HasSupportedCollisionOverlayCompanion))
        {
            return false;
        }

        var surfaceClock = PsxNativeColourPulse.HasPresentationClock(document);
        var dffAnimation = (expectedEntry.IsRwDff || expectedEntry.IsThps3Skater) && result.SourceDocument?.NativeSource is
            RenderWareDffNativeSource { SkaAnimations.Count: > 0 };
        var animatedModel = dffAnimation || result.HasRosterPose || result.HasNdsSelectionAnimation;
        if (document.Animations.Count != 0 && !surfaceClock && !animatedModel)
        {
            return false;
        }

        var state = _nativeHost.View.Snapshot;
        if (state.State != NativeSceneViewState.Presented || !state.CanCapture || !state.IsSourceCurrent ||
            state.Failure is not null || state.RetainedCleanupFailures != 0 ||
            !ReferenceEquals(state.Document, document) || state.SceneIndex is not { } sceneIndex ||
            (uint)sceneIndex >= (uint)document.Scenes.Count ||
            (!surfaceClock && !animatedModel && (state.ClipIndex is not null || state.IsPlaying)) ||
            state.AnimationTimeline is not null || !_native.IsCurrent(result, request.Snapshot, state.RequestIdentity))
        {
            return false;
        }

        var captureState = _nativeHost.View.CaptureState();
        if (captureState.SceneIndex != sceneIndex ||
            (!PsxNativeColourPulse.CanCapture(document, captureState) &&
             !DffSkaAnimationAdmission.CanCapture(result.SourceDocument, document, captureState) &&
             !result.CanCaptureRosterPose(document, captureState)))
        {
            return false;
        }

        captured = captureState;
        prepared = result;
        return true;
    }

    /// <summary>Reports completed native drainage, never just the renderer's initial Disposed state.</summary>
    public bool NativeResourcesRetired => (_native is null ||
        (_nativeRetired && _nativeHost!.View.Snapshot.RetainedCleanupFailures == 0)) &&
        (_world is null || _world.ResourcesRetired) && (_thaw is null || _thaw.ResourcesRetired);

    /// <summary>Notifies the pane when preview-dependent commands should refresh.</summary>
    public event EventHandler? PreviewChanged;

    /// <summary>Starts observed asynchronous retirement without blocking the UI context.</summary>
    public void Dispose() => _ = ObserveShutdownAsync();

    /// <summary>Closes admission and drains every preparation before retiring the borrowed native presenter.</summary>
    public ValueTask DisposeAsync()
    {
        if (_shutdown is null || _shutdown.IsFaulted || _shutdown.IsCanceled)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _shutdown = completion.Task;
            _disposed = true;
            _ps1Options?.SetView(null);
            _requestGeneration++;
            _viewer.ViewPoseCopied -= OnViewPoseCopied;
            if (_native is not null && !_nativeRetired)
            {
                _native.PresentationFailed -= OnNativePresentationFailed;
            }
            if (_world is not null)
            {
                _world.PresentationFailed -= OnWorldPresentationFailed;
                _world.ControlsHelpChanged -= OnWorldControlsHelpChanged;
            }
            if (_thaw is not null)
            {
                _thaw.PresentationFailed -= OnThawPresentationFailed;
                _thaw.ViewCopied -= OnThawViewCopied;
            }
            var previous = _current;
            _current = null;
            _previewSourcePath = null;
            _ = CompleteShutdownAsync(previous, completion);
        }
        return new ValueTask(_shutdown);
    }

    /// <summary>Contains the diagnostic observation for synchronous teardown callers.</summary>
    private async Task ObserveShutdownAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Mesh preview retirement failed: {0}", error); }
    }

    /// <summary>Drains native users before independently retiring their source roots and explicitly retrying earlier cleanup failures.</summary>
    /// <param name="previous">The final admitted request, whose preparation, fallback and capture must finish before source release.</param>
    /// <param name="completion">The shutdown marker published before cancellation or cleanup callbacks can reenter.</param>
    /// <remarks>Source cleanup failures never admit release before native drainage and never prevent an independent admitted root's first attempt.
    /// A retry snapshots earlier failed cleanup before this shutdown releases active roots; newly failed roots wait for a later explicit shutdown.</remarks>
    private async Task CompleteShutdownAsync(PreviewRequest? previous, TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        try
        {
            var cancellation = Start(() => previous?.Lifetime.CancelAsync() ?? Task.CompletedTask);
            var drain = Start(() =>
            {
                var retirement = _preparation.DisposeAsync();
                return retirement.AsTask();
            });
            var clear = Start(_viewer.ClearAsync);
            var thawClear = Start(() => _thaw?.ClearAsync() ?? Task.CompletedTask);
            await CollectAsync([cancellation, drain, clear, thawClear, previous?.Finished.Task ?? Task.CompletedTask,
                previous?.CaptureTask ?? Task.CompletedTask, previous?.FallbackTask ?? Task.CompletedTask,
                .. _retirements], failures);
            previous?.Lifetime.Dispose();
            if (_native is not null && !_nativeRetired)
            {
                try
                {
                    await _native.DisposeAsync();
                    _nativeRetired = true;
                    _nativeHost!.SetAnimationHost(null);
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (_world is not null)
            {
                try { await _world.DisposeAsync(); }
                catch (Exception error) { failures.Add(error); }
            }
            RemoveResolvedSourceFailures(failures);
            var canReleaseInputs = failures.Count == 0;
            if (canReleaseInputs)
            {
                var retry = Start(_sourceCleanup.RetryFailedAsync);
                foreach (var worldSource in _worldSources.ToArray())
                {
                    try { await ReleaseWorldSourceAsync(worldSource); }
                    catch (Exception error) { failures.Add(error); }
                }
                foreach (var inputs in _preparationInputs.ToArray())
                {
                    try { await ReleasePreparationInputAsync(inputs); }
                    catch (Exception error) { failures.Add(error); }
                }
                foreach (var lease in _sourceLeases.ToArray())
                {
                    try { await ReleaseSourceAsync(lease); }
                    catch (Exception error) { failures.Add(error); }
                }
                await CollectAsync([retry], failures);
                if (failures.Count == 0 && _sourceCleanup.HasPending)
                {
                    failures.Add(new InvalidOperationException("Preview sources still retain cleanup."));
                }
            }
            if (failures.Count != 0)
            {
                throw new AggregateException("Mesh preview retirement failed.", failures);
            }
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Removes only resolved typed source failures after every native owner proves complete retirement.</summary>
    /// <param name="failures">The current attempt's collected failures; unrelated errors remain cleanup blockers.</param>
    /// <remarks>
    ///     Shared diagnoses success through the exact claimed input's completed release, without invoking its owner.
    ///     Removing a settled retirement from tracking never changes the faulted task seen by its original callers.
    /// </remarks>
    private void RemoveResolvedSourceFailures(List<Exception> failures)
    {
        if (!NativeResourcesRetired)
        {
            return;
        }
        failures.RemoveAll(IsResolvedPreviewCleanupFailure);
        foreach (var retirement in _retirements.ToArray())
        {
            if (retirement.IsFaulted && retirement.Exception is { } failure &&
                IsResolvedPreviewCleanupFailure(failure))
            {
                _retirements.Remove(retirement);
            }
        }
    }

    private static bool IsResolvedPreviewCleanupFailure(Exception failure) => failure switch
    {
        ThawWorldzoneLevelPreview.RetirementException thaw => thaw.Resolved,
        AggregateException aggregate => aggregate.InnerExceptions.Count != 0 &&
            aggregate.InnerExceptions.All(IsResolvedPreviewCleanupFailure),
        _ => NativeSceneView.IsResolvedSourceCleanupFailure(failure)
    };

    /// <summary>Copies the existing compatibility camera with the selected source path.</summary>
    private void OnViewPoseCopied(object? sender, CapturedView view) => CopyViewArguments(view.ToArguments());

    private void OnThawViewCopied(object identity, ViewPose view)
    {
        if (_current is { Published: true, NativeShown: true, ThawShown: true } request &&
            IsCurrent(request) && ReferenceEquals(request.Result, identity))
        {
            CopyViewArguments(view.ToArguments());
        }
    }

    private void CopyViewArguments(string arguments)
    {
        var text = _previewSourcePath is { Length: > 0 } source
            ? $"# {source}{Environment.NewLine}{arguments}" : arguments;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        if (_current is { } request && IsCurrent(request))
        {
            request.Status.SetStatus($"View copied: {arguments}");
        }
    }

    /// <summary>Leaves WebView creation deferred for native-capable panes until compatibility is needed.</summary>
    public Task InitializeAsync() => _disposed || _native is not null || _world is not null ? Task.CompletedTask : _viewer.InitializeAsync();

    /// <summary>Preserves the content-based camera and walk-height policy.</summary>
    internal static bool IsLevelModel(MeshFileEntry entry) => entry.IsLevelContent;

    /// <summary>Prepares static content, admitting native arrays only under an exact current browser snapshot.</summary>
    public Task<IReadOnlyList<ModelVisibilityGroup>?> LoadPreviewAsync(
        MeshFileEntry entry, WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null, bool preserveCamera = false,
        bool includeLevelObjects = true, XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false)
    {
        var visibility = CopyVisibility(visibilityOverrides);
        var snapshot = _snapshot?.Invoke();
        var preferNative = (_native is not null || _world is not null) && snapshot is not null &&
            ReferenceEquals(entry.SourceLifetime?.Snapshot, snapshot);
        var preferNativePs2Level = preferNative && _thaw is not null && !_wireframe;
        var isLevel = !_modelPresentation && IsLevelModel(entry);
        // The readers count what they find and build; the status line shows the counts while the load runs.
        var meshes = new LoadTally();
        var textures = new LoadTally();
        return RunPreviewAsync(entry, snapshot, $"Converting {entry.FileName}...", token =>
            MeshConverterTabFileConverter.PreparePreview(entry, worldzoneTimeOfDay,
                gbaInspectionLight: MeshPreviewLighting.SkaterKey,
                visibilityOverrides: visibility, includeLevelObjects: includeLevelObjects,
                xbxSkeletonSelection: xbxSkeletonSelection, includeCollisionOverlay: includeCollisionOverlay,
                cancellationToken: token, preferNative: preferNative && _native is not null,
                preferNativeWorld: preferNative && _world is not null, animateNdsSelection: preferNative && entry.NdsSkater is not null,
                preferNativePs2Level: preferNativePs2Level, animateWibble: isLevel, meshes: meshes, textures: textures),
            isLevel, MeshLevelPolicy.ResolveWalkEyeHeight(entry.LevelFacts, isLevel), preserveCamera,
            tallies: [meshes, textures]);
    }

    /// <summary>Prepares one original animation document, admitting complete GBA morphs before compatibility encoding.</summary>
    /// <param name="character">The original selected model whose request retains its source and companions.</param>
    /// <param name="animation">The exact selected animation occurrence.</param>
    /// <param name="visibilityOverrides">Copied source visibility choices.</param>
    /// <param name="preserveCamera">Retains the existing same-source camera when requested.</param>
    /// <param name="animationSourceRig">The existing optional exact animation-source rig.</param>
    /// <param name="oneShot">The original PSX/N64 end-of-clip policy, unchanged for other families.</param>
    /// <param name="retainedXbxTargetRig">The captured exact target rig used by existing binding policy.</param>
    /// <param name="remainsSelected">Checks the exact pending animation choice after every asynchronous boundary.</param>
    /// <returns>Managed prepared content after reader retirement, or null when superseded before publication.</returns>
    public Task<PreparedAnimation?> PrepareAnimationAsync(
        MeshFileEntry character, AnimationProbe animation,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null, bool preserveCamera = false,
        SkaAnimationSourceRig? animationSourceRig = null, bool oneShot = false,
        XbxSkeletonSelection? retainedXbxTargetRig = null, Func<bool>? remainsSelected = null)
    {
        var visibility = CopyVisibility(visibilityOverrides);
        var snapshot = _snapshot?.Invoke();
        var preferNative = _native is not null && snapshot is not null &&
            ReferenceEquals(character.SourceLifetime?.Snapshot, snapshot);
        var generation = _requestGeneration;
        var completion = new TaskCompletionSource<PreparedAnimation?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var predecessor = Task.WhenAll(_animationPreparationTail, Start(_preparation.CancelAndDrainAsync));
        _animationPreparationTail = drained.Task;
        Track(drained.Task);
        _ = CompleteAnimationPreparationAsync(character, animation, snapshot, visibility, animationSourceRig,
            oneShot, retainedXbxTargetRig, preferNative, preserveCamera, generation, remainsSelected,
            predecessor, completion, drained);
        return completion.Task;
    }

    /// <summary>Stages parsing and material admission without withdrawing the accepted viewer, clock or export source.</summary>
    /// <param name="character">The captured character occurrence.</param>
    /// <param name="animation">The exact clip, whose additional catalog lease is retained by the caller.</param>
    /// <param name="snapshot">The captured character source.</param>
    /// <param name="visibility">Copied visibility choices.</param>
    /// <param name="sourceRig">The captured animation source rig.</param>
    /// <param name="oneShot">The existing clip-end policy.</param>
    /// <param name="targetRig">The captured target rig.</param>
    /// <param name="preferNative">Whether the existing native adapter is eligible.</param>
    /// <param name="preserveCamera">Whether the successful handoff retains the camera.</param>
    /// <param name="generation">The existing viewer generation, unchanged by this staging operation.</param>
    /// <param name="remainsSelected">The caller's latest-choice authority.</param>
    /// <param name="predecessor">Earlier staged cleanup and cancellation callbacks that must drain before reading again.</param>
    /// <param name="completion">The caller's result, settled only after input retirement.</param>
    /// <param name="drained">The successful drainage marker; operational failures remain on the caller's task.</param>
    /// <remarks>The existing viewer handoff is the boundary of this guarantee. Its native staging/mount failures
    /// keep their existing fallback behavior; this method does not reconstruct a retired native clock.</remarks>
    private async Task CompleteAnimationPreparationAsync(MeshFileEntry character, AnimationProbe animation,
        BrowserSnapshot? snapshot, IReadOnlyDictionary<string, bool>? visibility, SkaAnimationSourceRig? sourceRig,
        bool oneShot, XbxSkeletonSelection? targetRig, bool preferNative, bool preserveCamera, long generation,
        Func<bool>? remainsSelected, Task predecessor, TaskCompletionSource<PreparedAnimation?> completion,
        TaskCompletionSource drained)
    {
        PreviewRequest? staging = null;
        Exception? failure = null;
        PreparedAnimation? preparedAnimation = null;
        try
        {
            await predecessor;
            RequireSelection();
            if (_sourceCleanup.HasPending)
            {
                throw new InvalidOperationException("Previous preview inputs still require retirement.");
            }
            var status = _status ?? throw new InvalidOperationException("Preview status has not been configured.");
            var lease = character.SourceLifetime?.AcquireLease();
            if (lease is not null)
            {
                _sourceLeases.Add(lease);
            }
            staging = new PreviewRequest(generation, character, snapshot, lease, false, null, preserveCamera, status);
            MeshPreviewResult? prepared = null;
            await _preparation.RunOnContextAsync(async token =>
            {
                RequireSelection();
                MeshPreviewResult result;
                try
                {
                    result = await Task.Run(() => PrepareRequest(staging, prepareToken =>
                        MeshAnimatedPreviewPreparation.Prepare(character, animation, visibility, sourceRig, oneShot,
                            targetRig, preferNative, prepareToken), token), token);
                }
                finally { RetainPreparationInput(staging); }
                token.ThrowIfCancellationRequested();
                RequireSelection();
                if (result.SharedScene is null && result.GlbBytes is not { Length: > 0 })
                {
                    throw new InvalidDataException(result.Error ?? "The selected animation produced no geometry.");
                }
                if (result.SharedScene is { } scene)
                {
                    try
                    {
                        await Task.Run(() => NativeSceneMaterialAdmission.Validate(scene, scene.DefaultSceneIndex, token), token);
                    }
                    catch (NotSupportedException refusal) when (result.SourceDocument is { } document)
                    {
                        var compatibility = await Task.Run(() => ModelExportService.BuildGlbBytes(
                            result.ReadCompatibilityDocument?.Invoke(token) ?? document), token);
                        if (compatibility.GlbBytes is not { Length: > 0 })
                        {
                            throw new InvalidDataException("The selected animation produced no geometry.");
                        }
                        // The material admission's reason is shown with the compatibility picture, not discarded.
                        result = result with
                        {
                            GlbBytes = compatibility.GlbBytes,
                            SharedScene = null,
                            DrawRouteFactory = null,
                            PsxPacketDrawRouteFactory = null,
                            ApplicationTextures = null,
                            UnsupportedReason = refusal.Message
                        };
                    }
                }
                token.ThrowIfCancellationRequested();
                RequireSelection();
                return result;
            }, result => prepared = result, staging.Lifetime.Token);
            RequireSelection();
            if (prepared is not null)
            {
                preparedAnimation = new PreparedAnimation(character, snapshot, generation, prepared,
                    $"Building preview for {animation.DisplayName}...", preserveCamera);
            }
        }
        catch (OperationCanceledException) when (_disposed || generation != _requestGeneration ||
            snapshot?.CancellationToken.IsCancellationRequested == true || remainsSelected?.Invoke() == false)
        {
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (staging is not null)
            {
                staging.Finished.TrySetResult();
                try { await ReleaseStagedInputAsync(staging); }
                catch (Exception cleanup) { failure = failure is null ? cleanup : new AggregateException(failure, cleanup); }
                staging.Lifetime.Dispose();
            }
            drained.TrySetResult();
            if (failure is null)
            {
                completion.TrySetResult(preparedAnimation);
            }
            else
            {
                completion.TrySetException(failure);
            }
        }

        void RequireSelection()
        {
            if (_disposed || generation != _requestGeneration || snapshot?.CancellationToken.IsCancellationRequested == true ||
                !ReferenceEquals(snapshot, _snapshot?.Invoke()) || remainsSelected?.Invoke() == false)
            {
                throw new OperationCanceledException("The animation preparation was superseded.");
            }
        }
    }

    /// <summary>Retires only staged parser inputs, leaving the accepted native scene and its independent lease intact.</summary>
    /// <param name="staging">The drained preparation request; cleared fields prevent a second release.</param>
    /// <returns>Completion of the first cleanup attempt; failed owners remain in the existing retry registry.</returns>
    private async Task ReleaseStagedInputAsync(PreviewRequest staging)
    {
        if (staging.PreparationInput is { } inputs)
        {
            staging.PreparationInput = null;
            await ReleasePreparationInputAsync(inputs);
        }
        else if (staging.SourceLease is { } lease && _sourceLeases.Contains(lease))
        {
            await ReleaseSourceAsync(lease);
        }
    }

    /// <summary>Hands off a fully prepared, reader-retired candidate through the unchanged viewer replacement path.</summary>
    /// <param name="prepared">The exact staged candidate; no source is decoded again.</param>
    /// <param name="remainsSelected">The caller's captured choice and source authority.</param>
    /// <param name="publicationChanged">Withdraws or publishes accepted-choice authority before preview-dependent commands refresh.</param>
    /// <returns>Actual publication independently of optional visibility metadata.</returns>
    /// <remarks>Once this method begins RunPreviewAsync, native staging/mount failure keeps existing semantics.</remarks>
    public async Task<AnimationPreviewPublication> PublishAnimationAsync(PreparedAnimation prepared, Func<bool> remainsSelected,
        Action<bool> publicationChanged)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(remainsSelected);
        ArgumentNullException.ThrowIfNull(publicationChanged);
        if (_disposed || prepared.Generation != _requestGeneration ||
            prepared.Snapshot?.CancellationToken.IsCancellationRequested == true ||
            !ReferenceEquals(prepared.Snapshot, _snapshot?.Invoke()) || !remainsSelected())
        {
            return new AnimationPreviewPublication(false, null);
        }
        var groups = await RunPreviewAsync(prepared.Character, prepared.Snapshot, prepared.Message,
            _ => prepared.Result, false, null, prepared.PreserveCamera, publicationChanged);
        var published = _current is { Published: true } current && IsCurrent(current) &&
            ReferenceEquals(current.Result, prepared.Result);
        return new AnimationPreviewPublication(published, groups);
    }

    /// <summary>Managed candidate arrays and exact original request identity, without retained input handles.</summary>
    internal sealed record PreparedAnimation(MeshFileEntry Character, BrowserSnapshot? Snapshot, long Generation,
        MeshPreviewResult Result, string Message, bool PreserveCamera);

    /// <summary>Reports actual publication separately from optional visibility-group metadata.</summary>
    internal readonly record struct AnimationPreviewPublication(bool Published, IReadOnlyList<ModelVisibilityGroup>? VisibilityGroups);

    /// <summary>Preserves animated-preview autoplay only after the exact native scene is adopted and active.</summary>
    /// <param name="view">The just-adopted native model view owned by the existing presenter.</param>
    /// <param name="presentation">The adopted scene whose initial playback policy is already bound.</param>
    /// <exception cref="InvalidOperationException">The native view rejects the original selected clip's playback.</exception>
    /// <remarks>Static previews remain unchanged. The existing native clock and transport own looping and seeking;
    /// hidden panes do not start playback and source replacement retains the presenter's existing retirement path.</remarks>
    private void StartNativeAnimation(NativeSceneView view, NativeScenePresentation presentation)
    {
        if (!_active)
        {
            return;
        }

        MeshNativeScenePresentation.StartAnimationWhenReady(view, presentation);
    }

    /// <summary>Copies mutable options before the worker observes them.</summary>
    private static Dictionary<string, bool>? CopyVisibility(IReadOnlyDictionary<string, bool>? values) =>
        values is null ? null : new Dictionary<string, bool>(values, StringComparer.Ordinal);

    /// <summary>Serializes parser work and adoption while retaining cancellation after the worker completes.</summary>
    private async Task<IReadOnlyList<ModelVisibilityGroup>?> RunPreviewAsync(MeshFileEntry entry,
        BrowserSnapshot? snapshot, string loadingMessage, Func<CancellationToken, MeshPreviewResult> prepare,
        bool isLevel, double? walkEyeHeight, bool preserveCamera, Action<bool>? publicationChanged = null,
        LoadTally[]? tallies = null)
    {
        if (_disposed || entry.SourceLifetime?.Snapshot.CancellationToken.IsCancellationRequested == true ||
            (snapshot is not null && entry.SourceLifetime is { } owner && !ReferenceEquals(owner.Snapshot, snapshot)))
        {
            return null;
        }
        var admittedStatus = _status ?? throw new InvalidOperationException("Preview status has not been configured.");
        MediaInputLease? sourceLease;
        try { sourceLease = entry.SourceLifetime?.AcquireLease(); }
        catch (OperationCanceledException) { return null; }
        catch (ObjectDisposedException) { return null; }
        if (sourceLease is not null)
        {
            _sourceLeases.Add(sourceLease);
        }
        var previous = _current;
        var keepCamera = preserveCamera && ReferenceEquals(previous?.Snapshot, snapshot);
        var camera = keepCamera ? _native?.CaptureCameraState() : null;
        var worldCamera = keepCamera ? _world?.CaptureCamera() : null;
        var thawCamera = keepCamera && ReferenceEquals(previous?.Entry, entry) ? _thaw?.CaptureCamera() : null;
        var generation = ++_requestGeneration;
        var status = admittedStatus.WithStatusAuthority(() => !_disposed && generation == _requestGeneration &&
                (snapshot is null || !snapshot.CancellationToken.IsCancellationRequested &&
                    ReferenceEquals(snapshot, _snapshot?.Invoke())), CancellationToken.None);
        var request = new PreviewRequest(generation, entry, snapshot, sourceLease,
            isLevel, walkEyeHeight, preserveCamera, status);
        _current = request;
        _previewSourcePath = null;
        IReadOnlyList<ModelVisibilityGroup>? groups = null;
        try
        {
            var invalidate = InvalidateAsync(previous, clearViewer: false);
            publicationChanged?.Invoke(false);
            NotifyPreviewChanged();
            if (!IsCurrent(request))
            {
                return null;
            }
            await _preparation.RunOnContextAsync(token => MeshPreviewPublication.CompleteAsync(async () =>
            {
                try
                {
                    await invalidate;
                    RequireCurrent(request, token);
                    _viewer.SetError(null);
                    _viewer.SetInfo(loadingMessage);
                    _viewer.SetLoading(true);
                    // Meshes, then textures; a format whose reader does not count yet shows the plain loading text.
                    using var load = tallies is null ? null : LoadStatus.Begin(request.Status,
                        isLevel ? "MeshPreview.Status.LevelLoading" : "MeshPreview.Status.ModelLoading",
                        isLevel ? "MeshPreview.Status.LevelReading" : "MeshPreview.Status.ModelReading", null, tallies);
                    MeshPreviewResult result;
                    try
                    {
                        result = await Task.Run(() => PrepareRequest(request, prepare, token), token);
                    }
                    finally
                    {
                        RetainPreparationInput(request);
                    }
                    RequireCurrent(request, token);
                    request.Result = result;
                    request.GlbBytes = result.GlbBytes;
                    if (result.Ps2Level is { } ps2Level && _thaw is not null)
                    {
                        try
                        {
                            await _viewer.ClearAsync();
                            RequireCurrent(request, token);
                            _viewer.Visibility = Visibility.Collapsed;
                            _thaw.Show(ps2Level, result, thawCamera, _active, request.Lifetime.Token);
                            RequireCurrent(request, token);
                            request.ThawShown = true;
                            request.NativeShown = true;
                        }
                        catch (Exception error) when (error is not OperationCanceledException && IsCurrent(request))
                        {
                            RecordNativeFailure(request, error);
                            await _thaw.ClearAsync();
                            RequireCurrent(request, token);
                            await ShowCompatibilityAsync(request, token);
                        }
                    }
                    else if (result.NativeWorldCandidate && _world is not null && snapshot is not null)
                    {
                        try
                        {
                            if (!await TryShowWorldAsync(request, result, worldCamera, token))
                            {
                                await ShowCompatibilityAsync(request, token);
                            }
                        }
                        catch (Exception error) when (error is not OperationCanceledException && IsCurrent(request))
                        {
                            RecordNativeFailure(request, error);
                            await _world.ClearAsync();
                            RequireCurrent(request, token);
                            await ShowCompatibilityAsync(request, token);
                        }
                    }
                    else if (result.SharedScene is { } scene && _native is not null && snapshot is not null)
                    {
                        try
                        {
                            await Task.Run(() => NativeSceneMaterialAdmission.Validate(scene,
                                scene.DefaultSceneIndex, token), token);
                            RequireCurrent(request, token);
                            await _viewer.ClearAsync();
                            RequireCurrent(request, token);
                            _nativeHost!.Visibility = Visibility.Visible;
                            _nativeHost.SetAnimationHost(result.IsLivePsxLevel ? _psxAnimationHost : null);
                            _viewer.Visibility = Visibility.Collapsed;
                            var timeline = MeshNativeScenePresentation.CreateTimeline(scene, token);
                            var presentation = MeshNativeScenePresentation.Create(scene, result, timeline, camera,
                                _ps1Options?.Settings);
                            var shown = await _native.TryShowAsync(_ => Task.FromResult<NativeScenePresentation?>(presentation),
                                snapshot,
                                preserveCamera, MeshNativeScenePresentation.WalkEyeHeight(result, request.WalkEyeHeight),
                                camera, request.Status, request.Lifetime.Token);
                            RequireCurrent(request, token);
                            if (!shown)
                            {
                                throw _nativeHost.View.Snapshot.Failure ??
                                    new InvalidOperationException("Native scene adoption was rejected.");
                            }
                            MeshNativeScenePresentation.SeekShopIdle(_nativeHost.View, result, token);
                            if (result.IsLivePsxLevel && result.CollisionOverlay is not null)
                            {
                                _nativeHost.View.SetCollisionOverlayVisible(true);
                            }
                            request.NativeShown = true;
                            if (ListsPartsNotDrawn && result.NotDrawn is { Count: > 0 } notDrawn)
                            {
                                // The picture is drawn without these parts; the message names them beside it.
                                _nativeHost.SetMessage(new ScenePreviewMessage(
                                    Strings(request).GetString("MeshPreview.Message.PartsNotDrawn"), notDrawn: notDrawn));
                            }
                            _nativeHost.View.SetWireframe(_wireframe);
                            _native.SetPresentationActive(_active);
                            if (!result.HasNdsSelectionAnimation)
                            {
                                StartNativeAnimation(_nativeHost.View, presentation);
                            }
                        }
                        catch (Exception error) when (error is not OperationCanceledException && IsCurrent(request))
                        {
                            RecordNativeFailure(request, error);
                            RequireCurrent(request, token);
                            await _native.ClearAsync();
                            RequireCurrent(request, token);
                            await ShowCompatibilityAsync(request, token);
                        }
                    }
                    else
                    {
                        await ShowCompatibilityAsync(request, token);
                    }
                    RequireCurrent(request, token);
                    entry.TriangleCount = result.Triangles;
                    _previewSourcePath = entry.FilePath;
                    // Published only while a picture is drawn; a compatibility viewer that could not start draws none.
                    request.Published = MeshPreviewRefusal.IsPublished(request.NativeShown, request.Compatibility);
                    publicationChanged?.Invoke(request.Published);
                    RequireCurrent(request, token);
                    // A row whose message replaced the picture keeps it; without a native host it is the viewer's text.
                    if (request.Compatibility == MeshPreviewRefusal.Outcome.Drawn)
                    {
                        _viewer.SetInfo(MeshPreviewRefusal.CompatibilityInfo(Strings(request), result.Description,
                            RefusalReason(request)));
                    }
                    else if (request.Compatibility is null)
                    {
                        _viewer.SetInfo(result.Description);
                    }
                    load?.Finish(isLevel ? "MeshPreview.Status.LevelLoaded" : "MeshPreview.Status.ModelLoaded",
                        isLevel ? "MeshPreview.Status.LevelLoadedUncounted" : "MeshPreview.Status.ModelLoadedUncounted");
                    NotifyPreviewChanged();
                    return result.VisibilityGroups;
                }
                catch (Exception error) when (error is not OperationCanceledException && IsCurrent(request))
                {
                    request.Published = false;
                    publicationChanged?.Invoke(false);
                    RequireCurrent(request, token);
                    await _viewer.ClearAsync();
                    RequireCurrent(request, token);
                    ShowMessage(request, MeshPreviewRefusal.Describe(Strings(request), MeshPreviewRefusal.Outcome.Failed,
                        null, error.Message, null, null));
                    request.Status.ReportFailure(nameof(MeshConverterTabPreview), error);
                    NotifyPreviewChanged();
                    return null;
                }
                finally
                {
                    if (IsCurrent(request))
                    {
                        _viewer.SetLoading(false);
                    }
                }
            }, () => IsCurrent(request), () =>
            {
                request.Published = false;
                publicationChanged?.Invoke(false);
            }), result => groups = result, request.Lifetime.Token);
            return groups;
        }
        finally { request.Finished.TrySetResult(); }
    }

    /// <summary>Transfers an exact additional input lease only after the portable world adapter admits all content.</summary>
    private async Task<bool> TryShowWorldAsync(PreviewRequest request, MeshPreviewResult result,
        CameraNavigationState? camera, CancellationToken token)
    {
        if (result.SourceDocument is not { } document || request.Entry.SourceLifetime is not { } owner ||
            MeshConverterTabFileConverter.GetNativeSourceIdentity(request.Entry) is not { } identity)
        {
            return false;
        }
        var lease = owner.AcquireLease();
        _sourceLeases.Add(lease);
        DdmWorldDocumentSource? source;
        string? refusal = null;
        try
        {
            source = await Task.Run(() => DdmWorldDocumentSource.TryCreateSourceNative(document, identity,
                request.Snapshot!.Generation, lease, out var admitted, out refusal, request.Lifetime.Token, token)
                    ? admitted : null, token);
        }
        catch (Exception failure)
        {
            try { await ReleaseSourceAsync(lease); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        if (source is null)
        {
            // The placed-scene adapter's reason goes with the compatibility picture or the native host's message.
            request.WorldRefusal = refusal;
            await ReleaseSourceAsync(lease);
            return false;
        }
        _sourceLeases.Remove(lease);
        _worldSources.Add(source);
        request.WorldSource = source;
        RequireCurrent(request, token);
        await _viewer.ClearAsync();
        RequireCurrent(request, token);
        _viewer.Visibility = Visibility.Collapsed;
        if (_nativeHost is not null)
        {
            _nativeHost.Visibility = Visibility.Collapsed;
        }
        _thaw?.ShowPlacedHost();
        if (!await _world!.TryShowAsync(source, result, camera, request.Lifetime.Token))
        {
            RequireCurrent(request, token);
            throw new InvalidOperationException("Native world adoption was rejected.");
        }
        RequireCurrent(request, token);
        request.NativeShown = true;
        _world.View.SetWireframe(_wireframe);
        _world.SetPresentationActive(_active);
        return true;
    }

    /// <summary>Encodes only on compatibility demand and submits under the same source and request authority.</summary>
    /// <remarks>
    ///     A row without encoded geometry, or a compatibility viewer that could not start, shows why on the native host
    ///     and leaves the request unpublished (<see cref="MeshPreviewRefusal" />); otherwise the viewer draws the row and
    ///     the refusal reason goes on the line under its picture.
    /// </remarks>
    private async Task ShowCompatibilityAsync(PreviewRequest request, CancellationToken token)
    {
        RequireCurrent(request, token);
        request.NativeShown = false;
        request.ThawShown = false;
        request.Compatibility = null;
        request.MessageShown = false;
        _world?.SetVisible(false);
        _thaw?.HideLevelHost();
        if (_nativeHost is not null)
        {
            _nativeHost.SetAnimationHost(null);
            _nativeHost.Visibility = Visibility.Collapsed;
        }
        _viewer.Visibility = Visibility.Visible;
        var bytes = await EncodeCompatibilityAsync(request, token);
        RequireCurrent(request, token);
        if (bytes is { Length: > 0 })
        {
            await _viewer.InitializeAsync();
            RequireCurrent(request, token);
        }
        var outcome = MeshPreviewRefusal.Compatibility(bytes is { Length: > 0 }, _viewer.IsAvailable);
        request.Compatibility = outcome;
        if (outcome != MeshPreviewRefusal.Outcome.Drawn)
        {
            await _viewer.ClearAsync();
            RequireCurrent(request, token);
            ShowMessage(request, MeshPreviewRefusal.Describe(Strings(request), outcome, RefusalReason(request),
                request.Result?.Error, request.NativeFailure?.Message, _viewer.UnavailableReason,
                _viewer.RuntimeMissing));
            return;
        }
        await _viewer.LoadGlbAsync(bytes!, request.IsLevel, request.WalkEyeHeight, request.PreserveCamera, token);
        RequireCurrent(request, token);
        await _viewer.SetWireframeEnabledAsync(_wireframe);
        RequireCurrent(request, token);
        if (request.NativeFailure is { } error)
        {
            _viewer.SetError(MeshPreviewRefusal.NativeFailure(Strings(request), error.Message));
        }
    }

    /// <summary>Shows why the request has no picture: on the native model host, or on the viewer without one.</summary>
    /// <param name="request">The current request, which stays unpublished.</param>
    /// <param name="message">The localized message.</param>
    private void ShowMessage(PreviewRequest request, ScenePreviewMessage message)
    {
        request.NativeShown = false;
        request.ThawShown = false;
        _world?.SetVisible(false);
        _thaw?.HideLevelHost();
        if (_nativeHost is null)
        {
            // The compatibility-only controller has no native host; its viewer keeps showing text without a WebView.
            _viewer.Visibility = Visibility.Visible;
            _viewer.SetInfo(message.Summary);
            _viewer.SetError(message.Reason);
            return;
        }
        _viewer.Visibility = Visibility.Collapsed;
        _nativeHost.SetMessage(message);
        _nativeHost.Visibility = Visibility.Visible;
        request.MessageShown = true;
    }

    /// <summary>Gets the display-language catalog of the request's window.</summary>
    private static DisplayLanguage Strings(PreviewRequest request) => request.Status.Localization.Language;

    /// <summary>Joins why the native view did not take the request's row, or null when nothing names a reason.</summary>
    private static string? RefusalReason(PreviewRequest request) => request.Result is not { } result
        ? request.WorldRefusal
        : MeshPreviewRefusal.Reason(Strings(request), result.NativeDecline, result.NativeDeclineDetail,
            request.WorldRefusal ?? result.UnsupportedReason);

    /// <summary>Creates the compatibility payload from the original source inside the sole worker slot.</summary>
    private async Task<byte[]?> EncodeCompatibilityAsync(PreviewRequest request, CancellationToken token)
    {
        if (request.GlbBytes is { } bytes)
        {
            return bytes;
        }
        var result = request.Result;
        if (result is null || (result.SourceDocument is null && result.Ps2Level is null))
        {
            return null;
        }
        byte[]? converted;
        try
        {
            converted = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                ModelDocument document;
                try
                {
                    document = result.ReadCompatibilityDocument?.Invoke(token) ?? result.SourceDocument ??
                               result.Ps2Level!.ReadCompatibilityDocument(token);
                }
                catch (Exception error)
                {
                    request.PreparationRetirement = DdxCompanionTextureCache.GetRetirement(error);
                    throw;
                }
                var encoded = ModelExportService.BuildGlbBytes(document);
                token.ThrowIfCancellationRequested();
                return encoded.GlbBytes;
            }, token);
        }
        finally
        {
            RetainPreparationInput(request);
        }
        RequireCurrent(request, token);
        request.GlbBytes = converted;
        return converted;
    }

    /// <summary>Shares lazy capture encoding for views rendered through the compatibility PNG path.</summary>
    public Task<byte[]?> GetCaptureGlbAsync()
    {
        if (_current is not { Published: true } request || !IsCurrent(request) ||
            request.Result?.Ps2Level?.Scene.RenderWare is not null)
        {
            return Task.FromResult<byte[]?>(null);
        }
        if (request.GlbBytes is { } bytes)
        {
            return Task.FromResult<byte[]?>(bytes);
        }
        if (request.CaptureTask is not null)
        {
            return request.CaptureTask;
        }
        var completion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        request.CaptureTask = completion.Task;
        _ = CompleteCaptureAsync(request, completion);
        return completion.Task;
    }

    /// <summary>Queues encoding after adoption and any already pending fallback, without adding another worker.</summary>
    private async Task CompleteCaptureAsync(PreviewRequest request, TaskCompletionSource<byte[]?> completion)
    {
        try
        {
            await request.Finished.Task;
            if (request.FallbackTask is { } fallback)
            {
                await fallback;
            }
            byte[]? bytes = null;
            if (IsCurrent(request))
            {
                await _preparation.RunOnContextAsync(token => EncodeCompatibilityAsync(request, token),
                    result => bytes = result, request.Lifetime.Token);
            }
            completion.TrySetResult(IsCurrent(request) ? bytes : null);
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Tracks deferred rendering failure only for the exact adopted model, source and native request.</summary>
    private void OnNativePresentationFailed(object identity, BrowserSnapshot? snapshot, long nativeRequest, Exception error)
    {
        if (_current is not { } request || !IsCurrent(request) || request.FallbackTask is not null ||
            !ReferenceEquals(request.Result, identity) || !ReferenceEquals(request.Snapshot, snapshot) ||
            _native?.IsCurrent(identity, snapshot, nativeRequest) != true)
        {
            return;
        }
        QueueFallback(request, nativeRequest, error);
    }

    /// <summary>Routes deferred world failures through the existing latest-only compatibility fallback.</summary>
    private void OnWorldControlsHelpChanged(object? sender, EventArgs args)
    {
        WorldControlsHelpChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnWorldPresentationFailed(object identity, Exception error)
    {
        if (_current is not { } request || !IsCurrent(request) || request.FallbackTask is not null ||
            !ReferenceEquals(request.Result, identity) || _world?.IsCurrent(identity) != true)
        {
            return;
        }
        QueueFallback(request, _world.View.Snapshot.RequestIdentity, error);
    }

    private void OnThawPresentationFailed(object identity, Exception error)
    {
        if (_current is not { ThawShown: true, FallbackTask: null } request || !IsCurrent(request) ||
            !ReferenceEquals(request.Result, identity) || _thaw?.IsCurrent(identity) != true)
        {
            return;
        }
        QueueFallback(request, request.Generation, error);
    }

    private void QueueFallback(PreviewRequest request, long nativeRequest, Exception error)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        request.FallbackTask = completion.Task;
        Track(completion.Task);
        _ = CompleteFallbackAsync(request, nativeRequest, error, completion);
    }

    /// <summary>Checks the exact current native presentation against the request that reported a failure.</summary>
    private bool IsNativeCurrent(PreviewRequest request, long nativeRequest) => request switch
    {
        { ThawShown: true } => request.Generation == nativeRequest && _thaw?.IsCurrent(request.Result!) == true,
        { WorldSource: not null } => _world?.IsCurrent(request.Result!) == true &&
            _world.View.Snapshot.RequestIdentity == nativeRequest,
        _ => _native?.IsCurrent(request.Result!, request.Snapshot, nativeRequest) == true
    };

    /// <summary>Reveals only the current world selection's exact original browser row.</summary>
    private void NavigateWorldSource(NativeSceneInspectionSnapshot inspection)
    {
        if (!_active || _current is not { Published: true, NativeShown: true, WorldSource: not null } request ||
            !IsCurrent(request) || _world is null || !_world.IsCurrent(request.Result!) ||
            !_world.View.Snapshot.IsSourceCurrent)
        {
            return;
        }
        var current = _world.View.Inspection;
        if (inspection.SelectedTarget is not null && ReferenceEquals(inspection.Domain, current.Domain) &&
            inspection.SelectedTarget.Equals(current.SelectedTarget))
        {
            _navigateSource?.Invoke(request.Entry);
        }
    }

    /// <summary>Rechecks event authority after adoption settles, then falls back through the single preparation slot.</summary>
    private async Task CompleteFallbackAsync(PreviewRequest request, long nativeRequest, Exception error,
        TaskCompletionSource completion)
    {
        var thawFallback = request.ThawShown;
        try
        {
            await Task.Yield();
            await request.Finished.Task;
            if (!IsCurrent(request) || !IsNativeCurrent(request, nativeRequest))
            {
                return;
            }
            RecordNativeFailure(request, error);
            if (!IsCurrent(request) || !IsNativeCurrent(request, nativeRequest))
            {
                return;
            }
            await _preparation.RunOnContextAsync(async token =>
            {
                RequireCurrent(request, token);
                if (!IsNativeCurrent(request, nativeRequest))
                {
                    return false;
                }
                if (request.ThawShown)
                {
                    await _thaw!.ClearAsync();
                }
                else if (request.WorldSource is not null)
                {
                    await _world!.ClearAsync();
                }
                else
                {
                    await _native!.ClearAsync();
                }
                RequireCurrent(request, token);
                await ShowCompatibilityAsync(request, token);
                RequireCurrent(request, token);
                request.Published = MeshPreviewRefusal.IsPublished(request.NativeShown, request.Compatibility);
                NotifyPreviewChanged();
                return true;
            }, static _ => { }, request.Lifetime.Token);
        }
        catch (Exception failure)
        {
            Exception combined = new AggregateException("Native preview and compatibility fallback failed.", error, failure);
            if (IsCurrent(request))
            {
                request.Published = false;
                request.NativeShown = false;
                try
                {
                    await _viewer.ClearAsync();
                    if (IsCurrent(request))
                    {
                        ShowMessage(request, MeshPreviewRefusal.Describe(Strings(request),
                            MeshPreviewRefusal.Outcome.Failed, null, failure.Message, error.Message, null));
                        NotifyPreviewChanged();
                        if (IsCurrent(request))
                        {
                            request.Status.ReportFailure(nameof(MeshConverterTabPreview), combined);
                        }
                    }
                }
                catch (Exception diagnostic) { combined = new AggregateException(combined, diagnostic); }
            }
            // The WorldZone host owns any unresolved resources and ClearAsync retries them.
            // A reported fallback operation failure alone does not block source close.
            if (!thawFallback)
            {
                completion.TrySetException(combined);
            }
        }
        finally { completion.TrySetResult(); }
    }

    /// <summary>Preserves the original renderer error even if the diagnostic sink also fails.</summary>
    private void RecordNativeFailure(PreviewRequest request, Exception error)
    {
        request.NativeFailure = error;
        try { request.Status.ReportFailure(nameof(MeshConverterTabPreview), error); }
        catch (Exception diagnostic) { request.NativeFailure = new AggregateException(error, diagnostic); }
    }

    /// <summary>Publishes retained-pane activity to the shared presenter without replacing its camera or source.</summary>
    public void SetPresentationActive(bool active)
    {
        if (_disposed)
        {
            return;
        }
        _active = active;
        _native?.SetPresentationActive(active);
        _world?.SetPresentationActive(active);
        _thaw?.SetPresentationActive(active);
    }

    /// <summary>Applies the existing wireframe preference to the active renderer.</summary>
    public Task SetWireframeAsync(bool enabled)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        _wireframe = enabled;
        if (_current is { NativeShown: true, ThawShown: false } request && IsCurrent(request))
        {
            if (request.WorldSource is not null)
            {
                _world!.View.SetWireframe(enabled);
            }
            else
            {
                _nativeHost!.View.SetWireframe(enabled);
            }
            return Task.CompletedTask;
        }
        return _viewer.SetWireframeEnabledAsync(enabled);
    }

    /// <summary>Invalidates current publication and drains admitted work without closing future selection admission.</summary>
    public async Task ClearAsync()
    {
        if (_disposed)
        {
            return;
        }
        _requestGeneration++;
        var previous = _current;
        _current = null;
        _previewSourcePath = null;
        var clear = InvalidateAsync(previous, clearViewer: true);
        NotifyPreviewChanged();
        await Task.WhenAll(clear, _animationPreparationTail);
    }

    /// <summary>Starts cancellation and native invalidation before any await and retains the old lifetime through drainage.</summary>
    private Task InvalidateAsync(PreviewRequest? previous, bool clearViewer)
    {
        // A message about the previous row never stays beside the next one. It stood in for the viewer, so the next
        // row starts from the viewer and its loading text, as it did before messages moved to the native host.
        _nativeHost?.SetMessage(null);
        if (previous is { MessageShown: true } && _nativeHost is not null)
        {
            _nativeHost.Visibility = Visibility.Collapsed;
            _viewer.Visibility = Visibility.Visible;
        }
        var cancellation = Start(() => previous?.Lifetime.CancelAsync() ?? Task.CompletedTask);
        var drain = Start(_preparation.CancelAndDrainAsync);
        var nativeClear = Start(() => _native?.ClearAsync() ?? Task.CompletedTask);
        _nativeHost?.SetAnimationHost(null);
        var worldClear = Start(() => _world?.ClearAsync() ?? Task.CompletedTask);
        var thawClear = Start(() => _thaw?.ClearAsync() ?? Task.CompletedTask);
        var viewerClear = Start(clearViewer ? _viewer.ClearAsync : _viewer.CancelPendingLoadAsync);
        var retired = RetireRequestAsync(previous, [cancellation, drain, nativeClear, worldClear, thawClear, viewerClear]);
        Track(retired);
        return retired;
    }

    /// <summary>Disposes one canceled selection lifetime only after every caller and renderer has stopped using it.</summary>
    private async Task RetireRequestAsync(PreviewRequest? request, Task[] retirement)
    {
        List<Exception> failures = [];
        await CollectAsync(retirement, failures);
        // Operation errors have their own callers/observers; only unresolved retirement blocks a new selection.
        await Task.WhenAll(request?.Finished.Task ?? Task.CompletedTask,
            request?.CaptureTask ?? Task.CompletedTask, request?.FallbackTask ?? Task.CompletedTask)
            .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        request?.Lifetime.Dispose();
        if (failures.Count == 0 && request?.WorldSource is { } worldSource)
        {
            try { await ReleaseWorldSourceAsync(worldSource); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("World source retirement failed: {0}", error); }
        }
        if (failures.Count == 0 && request?.PreparationInput is { } inputs)
        {
            try { await ReleasePreparationInputAsync(inputs); }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("Preview preparation input retirement failed: {0}", error);
            }
        }
        else if (failures.Count == 0 && request?.SourceLease is { } lease)
        {
            try { await ReleaseSourceAsync(lease); }
            catch (Exception error)
            {
                // Readers have drained. Keep this final lease for a fresh cleanup attempt during
                // shutdown rather than turning its historical failure into a permanent drain failure.
                System.Diagnostics.Trace.TraceError("Preview source retirement failed: {0}", error);
            }
        }
        if (failures.Count != 0)
        {
            throw new AggregateException("Previous preview retirement failed.", failures);
        }
    }

    /// <summary>Transfers a drained world input to Shared's cleanup owner before invoking its first release.</summary>
    /// <param name="source">The exact world source whose presenter and request preparation have finished.</param>
    /// <returns>Completion of the first release; Shared retains failures for explicit shutdown retry.</returns>
    private async Task ReleaseWorldSourceAsync(DdmWorldDocumentSource source)
    {
        var cleanup = _sourceCleanup.Own(source)!;
        _worldSources.Remove(source);
        await cleanup.DisposeAsync();
    }

    /// <summary>Captures failed preparation owners on the worker before task cancellation can discard their markers.</summary>
    /// <param name="request">The exact retained request; its caller drains the worker before reading this transfer.</param>
    /// <param name="prepare">The original synchronous parser and material preparation.</param>
    /// <param name="token">The unchanged admitted preparation token.</param>
    /// <returns>The original complete preview result.</returns>
    /// <remarks>The failure is rethrown unchanged, including canceled and obsolete requests. Projection performs no disposal.</remarks>
    private static MeshPreviewResult PrepareRequest(PreviewRequest request,
        Func<CancellationToken, MeshPreviewResult> prepare, CancellationToken token)
    {
        try
        {
            return MeshNativeScenePresentation.WithOpeningCamera(request.Entry, prepare(token), token);
        }
        catch (Exception error)
        {
            request.PreparationRetirement = DdxCompanionTextureCache.GetRetirement(error);
            throw;
        }
    }

    /// <summary>Transfers failed prerequisites and their existing source lease to one tracked owner after preparation drains.</summary>
    /// <param name="request">The completed worker request, even if source or selection authority has changed.</param>
    /// <remarks>Called on the presentation context before error filtering. The lease cannot be released independently
    /// after transfer; a failed prerequisite keeps it reachable for explicit shutdown retry.</remarks>
    private void RetainPreparationInput(PreviewRequest request)
    {
        if (request.PreparationRetirement is not { } prerequisite || request.PreparationInput is not null)
        {
            return;
        }
        var inputs = request.SourceLease is { } lease
            ? new MediaInputOwner(prerequisite, lease)
            : new MediaInputOwner(prerequisite);
        _preparationInputs.Add(inputs);
        request.PreparationInput = inputs;
        if (request.SourceLease is { } transferred)
        {
            _sourceLeases.Remove(transferred);
        }
    }

    /// <summary>Transfers drained preparation prerequisites and their ordered source lease to Shared's cleanup owner.</summary>
    /// <param name="inputs">The tracked composite created after its request worker drained.</param>
    /// <returns>Completion of the first ordered retirement attempt; Shared retains the exact failed root for explicit shutdown retry.</returns>
    private async Task ReleasePreparationInputAsync(MediaInputOwner inputs)
    {
        var cleanup = _sourceCleanup.Own(inputs)!;
        _preparationInputs.Remove(inputs);
        await cleanup.DisposeAsync();
    }

    /// <summary>Transfers a drained request's retained catalog lease to Shared before invoking its first release.</summary>
    /// <param name="lease">The exact handle acquired before preparation started.</param>
    /// <returns>Completion after any final archive cleanup; failures remain available to shutdown.</returns>
    private async Task ReleaseSourceAsync(MediaInputLease lease)
    {
        var cleanup = _sourceCleanup.Own(lease)!;
        _sourceLeases.Remove(lease);
        await cleanup.DisposeAsync();
    }

    /// <summary>Keeps incomplete or failed cleanup reachable until shutdown observes it.</summary>
    private void Track(Task task)
    {
        _retirements.Add(task);
        _ = ObserveRetirementAsync(task);
    }

    /// <summary>Removes only successfully drained work; failed tasks remain reachable for shutdown aggregation.</summary>
    private async Task ObserveRetirementAsync(Task task)
    {
        await task.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        if (task.IsCompletedSuccessfully)
        {
            _retirements.Remove(task);
        }
        else if (task.Exception is { } error)
        {
            System.Diagnostics.Trace.TraceError("Preview cleanup failed: {0}", error);
        }
    }

    /// <summary>Captures synchronous cleanup failures so independent owners still drain.</summary>
    private static Task Start(Func<Task> action)
    {
        try { return action(); }
        catch (Exception error) { return Task.FromException(error); }
    }

    /// <summary>Observes every complete operation and retains all independent errors.</summary>
    private static async Task CollectAsync(Task[] tasks, List<Exception> failures)
    {
        var drain = Task.WhenAll(tasks);
        await drain.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        if (drain.Exception is { } error)
        {
            failures.AddRange(error.InnerExceptions);
        }
        else if (drain.IsCanceled)
        {
            failures.Add(new TaskCanceledException(drain));
        }
    }

    /// <summary>Checks source and selection authority without acquiring or transferring a browser lease.</summary>
    private bool IsCurrent(PreviewRequest request) => !_disposed && ReferenceEquals(_current, request) &&
        request.Generation == _requestGeneration && !request.Lifetime.IsCancellationRequested &&
        (request.Snapshot is null || !request.Snapshot.CancellationToken.IsCancellationRequested &&
            ReferenceEquals(request.Snapshot, _snapshot?.Invoke()));

    /// <summary>Reveals the exact retained input only while its native document and selected occurrence still own the request.</summary>
    /// <param name="inspection">The shared control's freshly validated selection; saved observations grant no authority.</param>
    private void NavigateNativeSource(NativeSceneInspectionSnapshot inspection)
    {
        var request = _current;
        if (!_active || request is not { NativeShown: true, Published: true } || !IsCurrent(request) ||
            request.Result?.SharedScene is not { } scene || _native is null || _nativeHost is null)
        {
            return;
        }
        var state = _nativeHost.View.Snapshot;
        var current = _nativeHost.View.Inspection;
        if (!_native.IsCurrent(request.Result, request.Snapshot, state.RequestIdentity) ||
            inspection.SelectedTarget is null ||
            !ReferenceEquals(inspection.Domain, current.Domain) ||
            !ReferenceEquals(inspection.Domain?.CatalogIdentity, scene) ||
            !inspection.SelectedTarget.Equals(current.SelectedTarget) ||
            inspection.SelectedNodeIndex != current.SelectedNodeIndex)
        {
            return;
        }
        _navigateSource?.Invoke(request.Entry);
    }

    /// <summary>Rejects obsolete continuations before they can mutate either renderer.</summary>
    private void RequireCurrent(PreviewRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(request))
        {
            throw new OperationCanceledException("The preview source or selection was replaced.", token);
        }
    }

    /// <summary>Retains one selected document and its cancellation independently of a completed worker invocation.</summary>
    private sealed class PreviewRequest(long generation, MeshFileEntry entry, BrowserSnapshot? snapshot,
        MediaInputLease? sourceLease, bool isLevel,
        double? walkEyeHeight, bool preserveCamera, ScopedWindowWorkflowServices status)
    {
        internal ScopedWindowWorkflowServices Status { get; } = status;
        internal long Generation { get; } = generation;
        internal MeshFileEntry Entry { get; } = entry;
        internal BrowserSnapshot? Snapshot { get; } = snapshot;
        internal MediaInputLease? SourceLease { get; } = sourceLease;
        /// <summary>Gets or sets failed preparation prerequisites transferred by the drained worker.</summary>
        internal IAsyncDisposable? PreparationRetirement { get; set; }
        /// <summary>Gets or sets the tracked composite owning prerequisites before the original source lease.</summary>
        internal MediaInputOwner? PreparationInput { get; set; }
        internal CancellationTokenSource Lifetime { get; } = CancellationTokenSource.CreateLinkedTokenSource(
            entry.SourceLifetime?.Snapshot.CancellationToken ?? snapshot?.CancellationToken ?? CancellationToken.None);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool IsLevel { get; } = isLevel;
        internal double? WalkEyeHeight { get; } = walkEyeHeight;
        internal bool PreserveCamera { get; } = preserveCamera;
        internal DdmWorldDocumentSource? WorldSource { get; set; }
        internal MeshPreviewResult? Result { get; set; }
        internal byte[]? GlbBytes { get; set; }
        internal bool NativeShown { get; set; }
        internal bool ThawShown { get; set; }
        internal bool IsNativeWorld => ThawShown || WorldSource is not null;
        internal bool Published { get; set; }
        /// <summary>Gets or sets what the compatibility path showed, or null while it was not taken.</summary>
        internal MeshPreviewRefusal.Outcome? Compatibility { get; set; }
        /// <summary>Gets or sets whether the native model host shows why this request has no picture.</summary>
        internal bool MessageShown { get; set; }
        /// <summary>Gets or sets the placed-scene adapter's reason for not taking the row.</summary>
        internal string? WorldRefusal { get; set; }
        internal Exception? NativeFailure { get; set; }
        internal Task<byte[]?>? CaptureTask { get; set; }
        internal Task? FallbackTask { get; set; }
    }
}
