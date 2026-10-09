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
    private bool _adopting;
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
            new NativeWorldScenePresenterOptions { InitialMode = initialMode });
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

    /// <summary>The exact native view used for source navigation and wireframe controls.</summary>
    internal NativeSceneView View => _presenter.SceneView;

    /// <summary>Whether native ownership has drained, including retryable renderer cleanup.</summary>
    internal bool ResourcesRetired => _retired && View.Snapshot.RetainedCleanupFailures == 0;

    /// <summary>Checks the adopted request without accepting an obsolete deferred failure.</summary>
    internal bool IsCurrent(object identity) => ReferenceEquals(_identity, identity);

    /// <summary>The current camera in the source's original coordinate frame.</summary>
    internal CameraNavigationState? CaptureCamera() => _presenter.CaptureCamera();

    /// <summary>Loads the admitted source through Shared's world composer without GLB transcoding.</summary>
    /// <returns>True after geometry is prepared and bound; the first presented frame follows asynchronously.</returns>
    internal async Task<bool> TryShowAsync(DdmWorldDocumentSource source, object identity,
        CameraNavigationState? camera, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _identity = identity;
        _pendingCamera = camera;
        _adopting = true;
        try
        {
            var scene = await source.LoadSceneAsync(source.DefaultEntry, cancellationToken);
            if (scene is null)
            {
                return false;
            }
            SetVisible(true);
            if (!await _presenter.SetPresentationAsync(scene, cancellationToken))
            {
                if (_presenter.Failure is { } failure)
                {
                    throw failure;
                }
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            _inspection.Bind(View, _navigateSource, cancellationToken);
            ApplyPendingCamera();
            return true;
        }
        finally { _adopting = false; }
    }

    /// <summary>Revokes inspection before draining native work; the caller releases source ownership afterward.</summary>
    internal async Task ClearAsync()
    {
        _identity = null;
        _pendingCamera = null;
        if (!_disposed)
        {
            _inspection.ClearBinding();
        }
        SetVisible(false);
        await _presenter.ClearAsync();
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
        _identity = null;
        if (!_disposed)
        {
            _disposed = true;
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
        if (_disposed || !_presenter.IsReady || _pendingCamera is not { } camera)
        {
            return;
        }
        _pendingCamera = null;
        _presenter.TryApplyCamera(camera);
    }

    /// <summary>Reports a deferred native failure under the exact adopted request identity.</summary>
    private void OnStateChanged(object? sender, EventArgs args)
    {
        ApplyPendingCamera();
        if (!_disposed && !_adopting && _identity is { } identity && _presenter.Failure is { } failure)
        {
            PresentationFailed?.Invoke(identity, failure);
        }
    }
}
