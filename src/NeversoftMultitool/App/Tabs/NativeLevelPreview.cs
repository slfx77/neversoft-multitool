using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Worlds;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Composes Shared's placed-scene viewport, camera settings and inspection in an existing preview layout.</summary>
/// <remarks>The mesh preview controller owns scheduling and source leases; this adapter owns only borrowed-graphics presentation.</remarks>
internal sealed class NativeLevelPreview : IAsyncDisposable
{
    private readonly ContentControl _host;
    private readonly ContentControl _settingsHost;
    private readonly NativeWorldScenePresenter _presenter;
    private readonly NativeSceneInspectionControls _inspection = new();
    private readonly Action<NativeSceneInspectionSnapshot> _navigateSource;
    private object? _identity;
    private long _revision;
    private bool _adopting;
    private bool _adopted;
    private CancellationToken _sourceCancellation;
    private NativeSceneCameraInput? _inspectionCamera;
    private long _inspectionRequest;
    private long _inspectionCameraBinding;
    private bool _refreshingInspection;
    private CameraNavigationState? _pendingCamera;
    private bool _disposed;
    private bool _retired;

    /// <summary>Attaches retained Shared controls without opening a source or creating a second browser.</summary>
    /// <param name="host">The pane's existing viewport slot.</param>
    /// <param name="settingsHost">The pane's existing display-settings slot.</param>
    /// <param name="graphics">The window graphics retained until this presenter retires.</param>
    /// <param name="window">The containing window's presentation services.</param>
    /// <param name="navigateSource">Reveals the exact current source row after inspection validation.</param>
    /// <param name="initialMode">The pane's navigation default, independent of parsed placement data.</param>
    internal NativeLevelPreview(ContentControl host, ContentControl settingsHost, Direct3D12Graphics graphics,
        IWindowWorkflowServices window, Action<NativeSceneInspectionSnapshot> navigateSource,
        CameraMotionMode initialMode = CameraMotionMode.Fly)
    {
        _host = host;
        _settingsHost = settingsHost;
        _navigateSource = navigateSource;
        _presenter = new NativeWorldScenePresenter(graphics,
            new NativeWorldScenePresenterOptions
            {
                InitialMode = initialMode,
                ColorDomain = NativeSceneColorDomain.DisplaySrgbOpaque,
                DepthFormat = NativeSceneDepthFormat.D24UnormS8,
                DrawRouteFactory = static document => new Rendering.DdmNativeSceneRoute(document),
                DrawScheduleFactory = Rendering.DdmNativeSceneProgram.CreateSchedule,
                ApplicationTexturesFactory = Rendering.DdmNativeSceneProgram.CreateTextures,
                BackgroundFactory = DdmNativeSceneAdapter.Background,
                AuthoredFilteringRequired = true
            });
        _presenter.StateChanged += OnStateChanged;
        _inspection.SetLocalization(window.Localization);
        _settingsHost.Content = _presenter.SettingsPanel;
        var layout = new Grid { RowSpacing = 8 };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(_presenter.View);
        Grid.SetRow(_inspection, 1);
        layout.Children.Add(_inspection);
        _host.Content = layout;
        SetVisible(false);
    }

    /// <summary>Raised only for a failure after a successful adoption; synchronous refusal belongs to its caller.</summary>
    internal event Action<object, Exception>? PresentationFailed;

    /// <summary>Whether the world viewer shows its controls help on the picture; Levels shows it under its stage.</summary>
    internal bool ShowControlsHelp
    {
        get => _presenter.ShowControlsHelp;
        set => _presenter.ShowControlsHelp = value;
    }

    /// <summary>The world viewer's controls help for its current camera, in the current language.</summary>
    internal string ControlsHelpText => _presenter.ControlsHelpText;

    /// <summary>Raised after <see cref="ControlsHelpText" /> changed.</summary>
    internal event EventHandler? ControlsHelpChanged
    {
        add => _presenter.ControlsHelpChanged += value;
        remove => _presenter.ControlsHelpChanged -= value;
    }

    /// <summary>The exact native view used for source navigation and wireframe controls.</summary>
    internal NativeSceneView View => _presenter.SceneView;

    /// <summary>Whether native ownership has drained, including retryable renderer cleanup.</summary>
    internal bool ResourcesRetired => _retired && View.Snapshot.RetainedCleanupFailures == 0;

    /// <summary>Checks the adopted request without accepting an obsolete deferred failure.</summary>
    internal bool IsCurrent(object identity) => ReferenceEquals(_identity, identity);

    /// <summary>The current camera in the source's original coordinate frame.</summary>
    internal CameraNavigationState? CaptureCamera() => _presenter.CaptureCamera();

    /// <summary>Loads the admitted source through Shared's world composer without GLB transcoding.</summary>
    /// <param name="source">The caller-retained placed source.</param>
    /// <param name="identity">The exact preview request identity.</param>
    /// <param name="camera">An optional same-source camera to restore after readiness.</param>
    /// <param name="cancellationToken">The admitted source lifetime.</param>
    /// <returns>True after geometry is prepared and bound; the first presented frame follows asynchronously.</returns>
    internal async Task<bool> TryShowAsync(DdmWorldDocumentSource source, object identity,
        CameraNavigationState? camera, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var revision = ++_revision;
        _identity = identity;
        _pendingCamera = camera;
        _sourceCancellation = cancellationToken;
        _adopting = true;
        _adopted = false;
        try
        {
            ClearInspectionBinding();
            if (!IsCurrentRequest(revision, identity))
            {
                return false;
            }
            var scene = await source.LoadSceneAsync(source.DefaultEntry, cancellationToken);
            if (scene is null || !IsCurrentRequest(revision, identity))
            {
                return false;
            }
            SetVisible(true);
            if (!IsCurrentRequest(revision, identity))
            {
                return false;
            }
            var shown = await _presenter.SetPresentationAsync(scene, cancellationToken);
            if (!IsCurrentRequest(revision, identity))
            {
                return false;
            }
            if (!shown)
            {
                if (_presenter.Failure is { } failure)
                {
                    throw failure;
                }
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            _adopted = true;
            ApplyPendingCamera();
            RefreshInspectionBinding();
            cancellationToken.ThrowIfCancellationRequested();
            return IsCurrentRequest(revision, identity);
        }
        finally
        {
            if (revision == _revision)
            {
                _adopting = false;
            }
        }
    }

    /// <summary>Revokes inspection before draining native work; the caller releases source ownership afterward.</summary>
    internal async Task ClearAsync()
    {
        var revision = ++_revision;
        _identity = null;
        _pendingCamera = null;
        _adopted = false;
        _sourceCancellation = default;
        ClearInspectionBinding();
        if (revision != _revision)
        {
            return;
        }
        SetVisible(false);
        if (revision == _revision)
        {
            await _presenter.ClearAsync();
        }
    }

    /// <summary>Stops hidden rendering while retaining the loaded source, camera and selection.</summary>
    internal void SetPresentationActive(bool active)
    {
        _presenter.SetPresentationActive(active);
        _inspection.IsEnabled = active;
    }

    /// <summary>Shows the mounted viewport and its camera settings together.</summary>
    internal void SetVisible(bool visible)
    {
        _host.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _settingsHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Retires Shared controls and graphics before the parent releases prepared inputs.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_retired)
        {
            return;
        }
        ++_revision;
        _identity = null;
        _pendingCamera = null;
        _adopted = false;
        _sourceCancellation = default;
        if (!_disposed)
        {
            _disposed = true;
            ClearInspectionBinding();
            _presenter.StateChanged -= OnStateChanged;
            _inspection.Dispose();
            SetVisible(false);
        }
        await _presenter.DisposeAsync();
        _retired = true;
        _host.Content = null;
        _settingsHost.Content = null;
    }

    /// <summary>Restores the same-source camera only after the existing camera controller accepts commands.</summary>
    private void ApplyPendingCamera()
    {
        if (_disposed || !_adopted || _sourceCancellation.IsCancellationRequested ||
            !_presenter.IsReady || _pendingCamera is not { } camera)
        {
            return;
        }
        _pendingCamera = null;
        _presenter.TryApplyCamera(camera);
    }

    /// <summary>Checks a reserved source operation after native callbacks or asynchronous scene preparation.</summary>
    /// <param name="revision">The operation's replacement revision.</param>
    /// <param name="identity">The original request identity.</param>
    /// <returns>Whether the same request still owns this adapter.</returns>
    private bool IsCurrentRequest(long revision, object identity) =>
        !_disposed && revision == _revision && ReferenceEquals(_identity, identity);

    /// <summary>Revokes borrowed inspection commands without changing camera, scene or selection ownership.</summary>
    private void ClearInspectionBinding()
    {
        _inspectionCamera = null;
        _inspectionRequest = 0;
        _inspectionCameraBinding = 0;
        if (!_disposed)
        {
            _inspection.ClearBinding();
        }
    }

    /// <summary>Rebinds only a changed request or camera binding, rechecking after reentrant native notifications.</summary>
    private void RefreshInspectionBinding()
    {
        if (_refreshingInspection)
        {
            return;
        }
        _refreshingInspection = true;
        try
        {
            while (!_disposed)
            {
                var state = View.Snapshot;
                var camera = _presenter.CameraInput;
                if (!_adopted || _identity is not { } identity || _sourceCancellation.IsCancellationRequested ||
                    !state.IsSourceCurrent || state.Document is null || camera is null)
                {
                    if (_inspectionCamera is not null)
                    {
                        ClearInspectionBinding();
                        continue;
                    }
                    return;
                }
                var revision = _revision;
                var binding = camera.BindingIdentity;
                if (_inspectionRequest == state.RequestIdentity && ReferenceEquals(_inspectionCamera, camera) &&
                    _inspectionCameraBinding == binding)
                {
                    return;
                }
                try
                {
                    _inspection.Bind(View, _navigateSource, camera, _sourceCancellation);
                }
                catch (Exception error) when ((error is OperationCanceledException or InvalidOperationException) &&
                                             !IsInspectionCurrent(revision, identity, state.RequestIdentity, camera, binding))
                {
                    ClearInspectionBinding();
                    continue;
                }
                if (!IsInspectionCurrent(revision, identity, state.RequestIdentity, camera, binding))
                {
                    ClearInspectionBinding();
                    continue;
                }
                _inspectionRequest = state.RequestIdentity;
                _inspectionCamera = camera;
                _inspectionCameraBinding = binding;
                return;
            }
        }
        finally { _refreshingInspection = false; }
    }

    /// <summary>Rejects a binding displaced while inspection controls were publishing native state.</summary>
    /// <param name="revision">The original source revision.</param>
    /// <param name="identity">The original request identity.</param>
    /// <param name="request">The native view's adopted request.</param>
    /// <param name="camera">The borrowed camera owner.</param>
    /// <param name="binding">The exact camera binding observed before publication.</param>
    /// <returns>Whether scene and camera still belong to the same admitted source.</returns>
    private bool IsInspectionCurrent(long revision, object identity, long request,
        NativeSceneCameraInput camera, long binding) =>
        IsCurrentRequest(revision, identity) && _adopted && !_sourceCancellation.IsCancellationRequested &&
        View.Snapshot is { IsSourceCurrent: true } state && state.RequestIdentity == request &&
        ReferenceEquals(_presenter.CameraInput, camera) && camera.BindingIdentity == binding;

    /// <summary>Reports a deferred native failure under the exact adopted request identity.</summary>
    private void OnStateChanged(object? sender, EventArgs args)
    {
        ApplyPendingCamera();
        RefreshInspectionBinding();
        if (!_disposed && !_adopting && _adopted && _identity is { } identity && _presenter.Failure is { } failure)
        {
            PresentationFailed?.Invoke(identity, failure);
        }
    }
}
