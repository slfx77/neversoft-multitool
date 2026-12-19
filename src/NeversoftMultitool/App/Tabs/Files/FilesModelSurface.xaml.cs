// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>
///     The 3D surface of the Files preview: the web viewer, the native scene view and the level viewers' host, one of
///     them visible, and the Files wireframe toggle over the picture of the viewers that have no toggle of their own
///     (<see cref="FilesModelViewing.ShowsFilesWireframe" />). <see cref="FilesModelPreview" /> decides what is shown.
/// </summary>
/// <remarks>
///     Use on the UI thread. <see cref="FilesViewer" /> attaches the preview before the first selection; until then
///     the surface shows nothing and the Files preview routes models to the picture or Contents.
/// </remarks>
public sealed partial class FilesModelSurface : UserControl, IFilesPreviewSurface
{
    private FilesModelPreview? _model;

    /// <summary>Creates the surface; the native view's automation identifiers start with "Files.Preview.Scene".</summary>
    public FilesModelSurface()
    {
        InitializeComponent();
        ModelScene.AutomationPrefix = "Files.Preview.Scene";
    }

    /// <inheritdoc />
    FilesPreviewSurface IFilesPreviewSurface.Kind => FilesPreviewSurface.Model;

    /// <inheritdoc />
    UIElement IFilesPreviewSurface.Element => this;

    /// <summary>The web viewer, for files the native viewers do not read.</summary>
    internal ModelViewerControl Web => ModelWeb;

    /// <summary>The native scene view.</summary>
    internal NativeScenePreview Scene => ModelScene;

    internal Ps1OriginalHardwareOptions OriginalHardware => ModelOriginalHardware;

    /// <summary>The host of the world view and the PS2 worldzone renderer.</summary>
    internal ContentControl LevelHost => ModelLevel;

    /// <summary>The Files wireframe toggle, on the picture of the level viewers and the web viewer.</summary>
    internal ToggleButton Wireframe => ModelWireframe;

    /// <summary>Connects the preview that decides what the viewers show.</summary>
    /// <param name="model">The preview.</param>
    /// <exception cref="ArgumentNullException">The preview is null.</exception>
    /// <exception cref="InvalidOperationException">A preview is attached already.</exception>
    internal void Attach(FilesModelPreview model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_model is not null)
        {
            throw new InvalidOperationException("The Files 3D surface is connected already.");
        }

        _model = model;
        model.ViewerChanged += OnViewerChanged;
        ModelWeb.SizeChanged += OnWebSizeChanged;
        PlaceWireframe();
    }

    /// <summary>Disconnects the preview; the surface shows nothing afterwards.</summary>
    internal void Detach()
    {
        if (_model is { } model)
        {
            model.ViewerChanged -= OnViewerChanged;
            ModelWeb.SizeChanged -= OnWebSizeChanged;
        }

        _model = null;
    }

    /// <inheritdoc />
    bool IFilesPreviewSurface.CanShow(BrowseNode node, BrowseTree tree) => _model?.CanShow(node, tree) == true;

    /// <inheritdoc />
    Task IFilesPreviewSurface.ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token) =>
        _model?.ShowAsync(node, tree, token) ?? Task.CompletedTask;

    /// <inheritdoc />
    ValueTask IFilesPreviewSurface.ClearAsync() => _model?.ClearAsync() ?? ValueTask.CompletedTask;

    /// <summary>Places the toggle for the viewer that now draws.</summary>
    /// <param name="sender">The preview.</param>
    /// <param name="args">Unused.</param>
    private void OnViewerChanged(object? sender, EventArgs args) => PlaceWireframe();

    /// <summary>Keeps the toggle below the web viewer's camera bar when the bar wraps to another line.</summary>
    /// <param name="sender">The web viewer.</param>
    /// <param name="args">Unused.</param>
    private void OnWebSizeChanged(object sender, SizeChangedEventArgs args) => PlaceWireframe();

    /// <summary>
    ///     Shows the Files toggle only for a viewer without its own, 8 DIP inside the picture's top right corner, as
    ///     the native view places its own (step 6). The web viewer keeps its camera bar above its picture, so there the
    ///     toggle lies below that bar.
    /// </summary>
    private void PlaceWireframe()
    {
        var viewer = _model?.Viewer ?? FilesModelViewer.None;
        ModelWireframe.Visibility = FilesModelViewing.ShowsFilesWireframe(viewer)
            ? Visibility.Visible
            : Visibility.Collapsed;
        var bar = viewer == FilesModelViewer.Web && ModelWeb.Content is Grid { RowDefinitions.Count: > 1 } web
            ? web.RowDefinitions[0].ActualHeight
            : 0;
        ModelWireframe.Margin = new Thickness(0, bar + SceneOverlayCornerLayout.Margin,
            SceneOverlayCornerLayout.Margin, 0);
    }
}
