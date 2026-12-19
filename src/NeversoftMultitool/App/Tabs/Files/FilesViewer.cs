// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Rendering;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The viewer interface of Files, laid out as BethesdaMultitool lays its viewer out (owner, December 7): nothing
///     fixed above the picture, the wireframe toggle on the picture, Save image and the camera on the Render rail page
///     (Shared <see cref="SceneRenderPane" />), and the level settings, skeleton and visibility groups in the Display
///     tab under the preview. It connects the 3D surface, the tab and the page, the window's graphics and the Files
///     view's visibility.
/// </summary>
/// <remarks>
///     <para>
///         One wireframe setting drives every viewer (review B4). The native view's own toggle lies on its picture
///         (Shared <see cref="Slfx77.Multitool.WinUI.Direct3D12.Scenes.NativeScenePreview.MoveCommandsOntoPicture" />);
///         the level viewers and the web viewer, which that toggle does not reach, show the Files toggle at the same
///         corner. A change from either is applied to every viewer and shown on the other toggle.
///     </para>
///     <para>Use on the UI thread.</para>
/// </remarks>
internal sealed class FilesViewer : IAsyncDisposable
{
    private const string SharedRenderIds = "SceneRender.";
    private const string FilesRenderIds = "Files.Render.";

    private readonly FrameworkElement _camera;
    private readonly FilesDisplayPane _display;
    private readonly FilesInspector _inspector;
    private readonly FilesModelPreview _model;
    private readonly SceneRenderPane _render;
    private readonly Action<BrowseNode> _reroute;
    private readonly FilesModelRows _rows;
    private readonly FilesModelSurface _surface;
    private readonly FrameworkElement _view;
    private readonly long _visibilityCallback;
    private bool _disposed;
    private LocalizationController? _localization;
    private bool _released;
    private ScopedWindowWorkflowServices? _status;

    /// <summary>Connects the surface, the tab and the page; models are shown once the window's graphics are configured.</summary>
    /// <param name="view">The Files view, whose visibility starts and stops native presentation.</param>
    /// <param name="surface">The 3D surface of the preview.</param>
    /// <param name="display">The Display tab.</param>
    /// <param name="render">The Render rail page's pane.</param>
    /// <param name="inspector">The Details and Display tabs and the Render page.</param>
    /// <param name="rows">The Models rows, shared with the model tiles.</param>
    /// <param name="reroute">Shows a node the 3D preview declined on its next surface.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesViewer(FrameworkElement view, FilesModelSurface surface, FilesDisplayPane display,
        SceneRenderPane render, FilesInspector inspector, FilesModelRows rows, Action<BrowseNode> reroute)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(reroute);
        _view = view;
        _surface = surface;
        _display = display;
        _render = render;
        _inspector = inspector;
        _rows = rows;
        _reroute = reroute;
        _model = new FilesModelPreview(surface.Web, surface.Scene, surface.LevelHost, surface.OriginalHardware, rows);
        surface.Attach(_model);
        // Step 6 opt-in: Save image and the camera go to the Render page, the wireframe toggle and Overlays onto the picture.
        var scene = surface.Scene;
        render.AutomationPrefix = "Files.Render";
        var capture = scene.RenderControls.DetachCaptureCommand();
        UseFilesIds(capture);
        render.Capture = capture;
        _camera = scene.DetachCameraControls();
        render.Camera = _camera;
        scene.MoveCommandsOntoPicture();
        display.Configure(() => _status);
        _model.Declined += OnDeclined;
        _model.Failed += OnFailed;
        _model.EntryChanged += OnEntryChanged;
        _model.GroupsChanged += OnGroupsChanged;
        _model.ViewerChanged += OnViewerChanged;
        _model.WireframeChanged += OnModelWireframeChanged;
        scene.RenderControls.WireframeChanged += OnSceneWireframeChanged;
        surface.Wireframe.Click += OnFilesWireframeClick;
        display.VisibilityChanged += OnVisibilityRequested;
        display.SkeletonChanged += OnReloadRequested;
        _visibilityCallback = view.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnViewVisibilityChanged);
        _model.SetActive(view.Visibility == Visibility.Visible);
    }

    /// <summary>Whether the native resources borrowed from the window's graphics have retired.</summary>
    internal bool NativeResourcesRetired => _model.NativeResourcesRetired;

    /// <summary>Uses the pane's newest status for previews, reports and the skeleton pickers.</summary>
    /// <param name="status">The pane's status service.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _status = status;
        _model.ConfigureStatus(status);
    }

    /// <summary>Uses the window's language for the tabs and the capture reason.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (_disposed || _localization is not null)
        {
            return;
        }

        _localization = localization;
        _display.Initialize(localization);
        ApplyCaptureReason();
    }

    /// <summary>
    ///     Makes the 3D preview with the window's graphics; MainWindow calls it beside Models and Levels. A pick in the
    ///     native view has no column to bring back: the shown file's row is in the gallery, which the asset layout never
    ///     collapses.
    /// </summary>
    /// <param name="graphics">The window's graphics, released after <see cref="NativeResourcesRetired" />.</param>
    /// <param name="window">The window's services for the Files pane.</param>
    internal void ConfigureNativePreview(Direct3D12Graphics graphics, IWindowWorkflowServices window) =>
        _model.ConfigureNativePreview(graphics, window, _display.LevelSettingsHost, static () => { });

    /// <summary>Forgets the tree and retires the loose files' lifetime, after the preview and the tiles stopped reading.</summary>
    /// <returns>Completion of the retirement.</returns>
    internal ValueTask ReleaseSourceAsync()
    {
        _model.DetachTree();
        return _rows.ReleaseAsync();
    }

    /// <summary>Tries the 3D preview's native retirement again after a failed attempt; MainWindow's retry calls it.</summary>
    /// <returns>Completion after the attempt.</returns>
    internal ValueTask RetireNativeAsync() => _model.DisposeAsync();

    /// <summary>Retires the 3D preview, then the web viewer, and stops following the tabs and the view.</summary>
    /// <returns>Completion; a native retirement failure is rethrown after the rest was retired.</returns>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _view.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _visibilityCallback);
            _model.Declined -= OnDeclined;
            _model.Failed -= OnFailed;
            _model.EntryChanged -= OnEntryChanged;
            _model.GroupsChanged -= OnGroupsChanged;
            _model.ViewerChanged -= OnViewerChanged;
            _model.WireframeChanged -= OnModelWireframeChanged;
            _surface.Scene.RenderControls.WireframeChanged -= OnSceneWireframeChanged;
            _surface.Wireframe.Click -= OnFilesWireframeClick;
            _display.VisibilityChanged -= OnVisibilityRequested;
            _display.SkeletonChanged -= OnReloadRequested;
        }

        try
        {
            await _model.DisposeAsync();
        }
        finally
        {
            if (!_released)
            {
                _released = true;
                _surface.Detach();
                _display.Dispose();
                _inspector.Dispose();
                // The web viewer's browser process outlives the window unless it is closed, as Levels closes its own.
                _surface.Web.Dispose();
            }
        }
    }

    /// <summary>
    ///     Gives Save image, its Copy capture command item and its status line Files' own automation identities
    ///     (Files.Render.SaveImage, .CopyCaptureCommand, .Status) in place of the Shared ones the Models preview also
    ///     shows (review C11). Shared sets them once, when the controls are made, so they stay as set here.
    /// </summary>
    /// <param name="capture">The panel the render controls' DetachCaptureCommand returned.</param>
    private static void UseFilesIds(FrameworkElement capture)
    {
        if (capture is not Panel panel)
        {
            return;
        }

        foreach (var element in panel.Children)
        {
            UseFilesId(element);
            if (element is SplitButton save)
            {
                // The copy item joins the button's menu only once a preview offers a capture command.
                save.RegisterPropertyChangedCallback(SplitButton.FlyoutProperty, static (sender, _) =>
                {
                    if (((SplitButton)sender).Flyout is MenuFlyout menu)
                    {
                        foreach (var item in menu.Items)
                        {
                            UseFilesId(item);
                        }
                    }
                });
            }
        }
    }

    /// <summary>Replaces a Shared render identity with the Files one of the same name.</summary>
    /// <param name="element">A render command or its status line.</param>
    private static void UseFilesId(DependencyObject element)
    {
        var id = AutomationProperties.GetAutomationId(element);
        if (id?.StartsWith(SharedRenderIds, StringComparison.Ordinal) == true)
        {
            AutomationProperties.SetAutomationId(element, FilesRenderIds + id[SharedRenderIds.Length..]);
        }
    }

    /// <summary>Shows a declined node on the Files preview's next surface.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="node">The declined node.</param>
    private void OnDeclined(object? sender, BrowseNode node)
    {
        if (!_disposed)
        {
            _reroute(node);
        }
    }

    /// <summary>Reports a scanner failure in the window status.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="error">The failure.</param>
    private void OnFailed(object? sender, Exception error) => Report(error);

    /// <summary>Shows the Display tab and the Render page while a file is shown, with the file's skeleton and groups.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="entry">The shown file's Models row, or null.</param>
    private void OnEntryChanged(object? sender, MeshFileEntry? entry)
    {
        _display.Show(entry);
        _inspector.SetViewerPanels(entry is not null);
    }

    /// <summary>Lists the visibility groups of a prepared preview.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="groups">The file and its groups.</param>
    private void OnGroupsChanged(object? sender, FilesModelGroups groups) =>
        _display.ApplyGroups(groups.Entry, groups.Groups);

    /// <summary>Fits the Render page to the viewer that now draws: its camera commands and why Save image is not available.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="args">Unused.</param>
    private void OnViewerChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        var camera = FilesModelViewing.ShowsSceneCamera(_model.Viewer) ? _camera : null;
        if (!ReferenceEquals(_render.Camera, camera))
        {
            _render.Camera = camera;
        }

        ApplyCaptureReason();
    }

    /// <summary>Shows the setting on the Files toggle after it changed from either toggle.</summary>
    /// <param name="sender">The 3D preview.</param>
    /// <param name="args">Unused.</param>
    private void OnModelWireframeChanged(object? sender, EventArgs args) =>
        _surface.Wireframe.IsChecked = _model.Wireframe;

    /// <summary>Applies the native view's toggle to every viewer.</summary>
    /// <param name="sender">The native view's render commands.</param>
    /// <param name="args">Unused.</param>
    private void OnSceneWireframeChanged(object? sender, EventArgs args) =>
        _ = ApplyWireframeAsync(_surface.Scene.RenderControls.Wireframe);

    /// <summary>Applies the Files toggle to every viewer.</summary>
    /// <param name="sender">The Files toggle.</param>
    /// <param name="args">Unused.</param>
    private void OnFilesWireframeClick(object sender, RoutedEventArgs args) =>
        _ = ApplyWireframeAsync(_surface.Wireframe.IsChecked == true);

    /// <summary>Applies the shown file's new visibility choices.</summary>
    private void OnVisibilityRequested(object? sender, MeshFileEntry entry) => _ = ReloadAsync(entry, true, visibilityOnly: true);

    /// <summary>Prepares the shown file again after its skeleton changed.</summary>
    /// <param name="sender">The Display tab.</param>
    /// <param name="entry">The file whose settings changed.</param>
    private void OnReloadRequested(object? sender, MeshFileEntry entry) => _ = ReloadAsync(entry, true);

    /// <summary>Starts or stops native presentation as Files is shown or hidden.</summary>
    /// <param name="sender">The Files view.</param>
    /// <param name="property">Its visibility property.</param>
    private void OnViewVisibilityChanged(DependencyObject sender, DependencyProperty property) =>
        _model.SetActive(!_disposed && _view.Visibility == Visibility.Visible);

    /// <summary>Applies a wireframe setting, and shows a worldzone level again on a viewer that follows it.</summary>
    /// <param name="enabled">The new setting.</param>
    /// <returns>Completion; failures are reported in the window status.</returns>
    private async Task ApplyWireframeAsync(bool enabled)
    {
        try
        {
            if (await _model.SetWireframeAsync(enabled) && _model.Entry is { } entry)
            {
                await ReloadAsync(entry, false);
            }
        }
        catch (Exception error)
        {
            Report(error);
        }
    }

    /// <summary>Applies the Display tab's choices, preparing the shown file again if necessary.</summary>
    /// <param name="entry">The file; another file's request is ignored.</param>
    /// <param name="preserveCamera">Whether the camera stays.</param>
    /// <param name="visibilityOnly">Whether only the states of visibility groups have changed.</param>
    /// <returns>Completion; failures are reported in the window status.</returns>
    private async Task ReloadAsync(MeshFileEntry entry, bool preserveCamera, bool visibilityOnly = false)
    {
        try
        {
            if (!_disposed && ReferenceEquals(_model.Entry, entry))
            {
                var visibility = _display.Overrides(entry);
                if (!visibilityOnly || visibility is null || !_model.TryApplyNativeVisibility(entry, visibility))
                {
                    await _model.ReloadAsync(visibility, preserveCamera);
                }
            }
        }
        catch (Exception error)
        {
            Report(error);
        }
    }

    /// <summary>Binds the Render page's reason for the viewer that draws, or clears it.</summary>
    private void ApplyCaptureReason()
    {
        if (_disposed)
        {
            return;
        }

        var key = FilesModelViewing.CaptureUnavailableKey(_model.Viewer);
        if (_localization is not { } localization)
        {
            _render.UnavailableReason = null;
        }
        else if (key is null)
        {
            localization.SetRaw(_render, SceneRenderPane.UnavailableReasonProperty, null);
        }
        else
        {
            localization.Bind(_render, SceneRenderPane.UnavailableReasonProperty, key);
        }
    }

    /// <summary>Writes a failure of the 3D preview to the window status for this pane.</summary>
    /// <param name="error">The failure.</param>
    private void Report(Exception error)
    {
        if (!_disposed)
        {
            _status?.SetStatusResource("Files.Status.PreviewFailed", error.Message);
        }
    }
}
