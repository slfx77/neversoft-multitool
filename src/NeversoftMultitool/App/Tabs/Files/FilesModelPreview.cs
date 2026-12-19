// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The 3D preview of Files. A model or level file is shown by the controller the Models and Levels views use
///     (<see cref="MeshConverterTabPreview" />), built as Levels builds it: a mesh in the native scene view, a placed DDM
///     level in the world view, a PS2 worldzone in the worldzone renderer, anything else in the web viewer. The row is
///     the Models view's own (<see cref="FilesModelRows" />), so Files shows what Models and Levels show.
/// </summary>
/// <remarks>
///     <para>
///         Review A1: the controller is made with the Levels constructor alone. That constructor already makes the
///         world view for placed DDMs, so calling ConfigurePlacedModels after it, as Models does after its own
///         constructor, throws; level content therefore opens with the level camera, as in Levels.
///     </para>
///     <para>
///         Use on the UI thread. A file the Models scanner declines is handed back to the Files preview
///         (<see cref="Declined" />), which shows it on its next surface, such as a PSX's first texture. The J2ME rider
///         strip and the skater-select portrait stay in Models (review B9): their rows are never scanned here.
///     </para>
/// </remarks>
internal sealed class FilesModelPreview : IAsyncDisposable
{
    private readonly ContentControl _level;
    private readonly Ps1OriginalHardwareOptions _ps1Options;
    private readonly FilesModelRows _rows;
    private readonly NativeScenePreview _scene;
    private readonly ModelViewerControl _web;
    private bool _active = true;
    private bool _disposed;
    private MeshConverterTabPreview? _preview;
    private Action? _reveal;
    private ContentControl? _settings;
    private Shown? _shown;
    private ScopedWindowWorkflowServices? _status;
    private BrowseTree? _tree;
    private bool _wireframe;

    /// <summary>Borrows the surface's viewers; nothing is shown until the window's graphics are configured.</summary>
    /// <param name="web">The web viewer.</param>
    /// <param name="scene">The native scene view.</param>
    /// <param name="level">The level viewers' host.</param>
    /// <param name="ps1Options">The hardware choices of the native packet viewer.</param>
    /// <param name="rows">The Models rows shared with the model tiles.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesModelPreview(ModelViewerControl web, NativeScenePreview scene, ContentControl level,
        Ps1OriginalHardwareOptions ps1Options, FilesModelRows rows)
    {
        ArgumentNullException.ThrowIfNull(web);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(ps1Options);
        ArgumentNullException.ThrowIfNull(rows);
        _web = web;
        _scene = scene;
        _level = level;
        _ps1Options = ps1Options;
        _rows = rows;
    }

    /// <summary>Raised after a file was declined, so the Files preview shows it on its next surface.</summary>
    internal event EventHandler<BrowseNode>? Declined;

    /// <summary>Raised when the Models scanner failed on a file; the file is declined as well.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>Raised when another file's row is shown, or none (null).</summary>
    internal event EventHandler<MeshFileEntry?>? EntryChanged;

    /// <summary>Raised after a preview was prepared, with the file's visibility groups (null when unavailable).</summary>
    internal event EventHandler<FilesModelGroups>? GroupsChanged;

    /// <summary>Raised when another viewer may draw the preview (<see cref="Viewer" />).</summary>
    internal event EventHandler? ViewerChanged;

    /// <summary>Raised after the wireframe setting changed value (<see cref="Wireframe" />).</summary>
    internal event EventHandler? WireframeChanged;

    /// <summary>The viewer that draws the shown file; None while it is read or nothing is shown.</summary>
    internal FilesModelViewer Viewer => _preview is { } preview && _shown is not null
        ? FilesModelViewing.Of(preview.HasPreview, preview.IsNativeMeshPreview, preview.IsWorldPreview)
        : FilesModelViewer.None;

    /// <summary>The shown file's Models row, or null.</summary>
    internal MeshFileEntry? Entry => _shown?.Entry;

    /// <summary>The wireframe setting every viewer draws with.</summary>
    internal bool Wireframe => _wireframe;

    /// <summary>Whether the native resources borrowed from the window's graphics have retired.</summary>
    internal bool NativeResourcesRetired => _preview?.NativeResourcesRetired != false;

    /// <summary>Makes the preview controller with the window's graphics, as Levels makes its own.</summary>
    /// <param name="graphics">The window's graphics, released only after <see cref="NativeResourcesRetired" />.</param>
    /// <param name="window">The window's services for this pane.</param>
    /// <param name="settings">The Display pane's slot for the level viewers' camera and display settings.</param>
    /// <param name="reveal">Brings the browser column back, when the shown file is picked in the native view.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The preview is already configured.</exception>
    /// <exception cref="ObjectDisposedException">The preview was disposed.</exception>
    internal void ConfigureNativePreview(Direct3D12Graphics graphics, IWindowWorkflowServices window,
        ContentControl settings, Action reveal)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reveal);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_preview is not null)
        {
            throw new InvalidOperationException("The Files 3D preview is already configured.");
        }

        _settings = settings;
        _reveal = reveal;
        var preview = new MeshConverterTabPreview(_web, _scene, _level, settings, graphics, window,
            () => _tree?.Snapshot, _ps1Options, Reveal);
        _preview = preview;
        if (_status is { } status)
        {
            preview.ConfigureStatus(status);
        }

        preview.PreviewChanged += OnPreviewChanged;
        preview.SetPresentationActive(_active);
        settings.Visibility = Visibility.Collapsed;
    }

    /// <summary>Uses the pane's newest status for later previews.</summary>
    /// <param name="status">The pane's status service.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _status = status;
        if (!_disposed)
        {
            _preview?.ConfigureStatus(status);
        }
    }

    /// <summary>Whether the 3D preview can show a node: a model or level file the scanner did not decline.</summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">Its tree.</param>
    /// <returns>True when <see cref="ShowAsync" /> may show it.</returns>
    internal bool CanShow(BrowseNode node, BrowseTree tree) =>
        !_disposed && _preview is not null && _rows.Prepare(node, tree) is { Declined: false };

    /// <summary>
    ///     Scans the file once on a worker, holding its lifetime's lease, then prepares and shows its preview. When the
    ///     token is canceled the wait ends at once; a scan still running keeps its lease until it ends. The previous
    ///     file's preparation is canceled and drained first: the Files preview does not retire a surface that shows
    ///     the next file too, and the controller would otherwise go on preparing, and publish, the previous file
    ///     until this file's scan ended.
    /// </summary>
    /// <param name="node">A node <see cref="CanShow" /> accepted.</param>
    /// <param name="tree">Its tree.</param>
    /// <param name="token">Live while the node is shown; the wait ends when it is canceled.</param>
    /// <returns>Completion after the preview was shown, the file declined, or the token canceled.</returns>
    internal async Task ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        if (_disposed || _preview is null || token.IsCancellationRequested)
        {
            return;
        }

        _tree = tree;
        if (_shown is not null)
        {
            // The previous file stays the shown entry, so the Display or Render tab the person chose stays chosen.
            await _preview.ClearAsync();
            if (_disposed || token.IsCancellationRequested)
            {
                return;
            }
        }

        if (_rows.Prepare(node, tree) is not { Declined: false } row)
        {
            Decline(node);
            return;
        }

        MediaInputLease lease;
        try
        {
            lease = row.Lifetime.AcquireLease();
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing; the reset or the next selection takes over.
            return;
        }

        var scan = ScanAsync(row, lease, token);
        MeshFileEntry? entry;
        try
        {
            entry = await scan.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = ObserveAsync(scan);
            return;
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
            Decline(node);
            return;
        }

        if (_disposed || token.IsCancellationRequested)
        {
            return;
        }

        if (entry is null)
        {
            Decline(node);
            return;
        }

        var shown = new Shown(entry, row, token);
        _shown = shown;
        EntryChanged?.Invoke(this, entry);
        await LoadAsync(shown, null, false);
    }

    /// <summary>Prepares the shown file again, with other visibility groups or another skeleton.</summary>
    /// <param name="visibility">The visibility overrides of the Display pane, or null.</param>
    /// <param name="preserveCamera">Whether the camera stays where the person left it.</param>
    /// <returns>Completion after the preview was shown again or the shown file changed.</returns>
    internal Task ReloadAsync(IReadOnlyDictionary<string, bool>? visibility, bool preserveCamera) =>
        _disposed || _preview is null || _shown is not { } shown || shown.Token.IsCancellationRequested
            ? Task.CompletedTask
            : LoadAsync(shown, visibility, preserveCamera);

    /// <summary>Applies visibility choices to the exact shown model when the native view retains its parts.</summary>
    internal bool TryApplyNativeVisibility(MeshFileEntry entry, IReadOnlyDictionary<string, bool> visibility) =>
        !_disposed && _shown is { } shown && ReferenceEquals(shown.Entry, entry) && !shown.Token.IsCancellationRequested &&
        _preview?.TryApplyNativeVisibility(entry, visibility) == true;

    /// <summary>Applies the wireframe setting to every viewer.</summary>
    /// <param name="enabled">The new setting.</param>
    /// <returns>
    ///     True when the shown file must be prepared again to follow it: a level the worldzone renderer, which draws
    ///     no wireframe, drew (<see cref="FilesModelViewing.ReloadsForWireframe" />).
    /// </returns>
    internal async Task<bool> SetWireframeAsync(bool enabled)
    {
        if (_disposed || _wireframe == enabled)
        {
            return false;
        }

        _wireframe = enabled;
        WireframeChanged?.Invoke(this, EventArgs.Empty);
        if (_preview is not { } preview)
        {
            return false;
        }

        await preview.SetWireframeAsync(enabled);
        return _shown is { } shown && FilesModelViewing.ReloadsForWireframe(shown.Row.WorldzoneRoute, true);
    }

    /// <summary>Stops or resumes native presentation while Files is hidden or shown.</summary>
    /// <param name="active">Whether Files is shown.</param>
    internal void SetActive(bool active)
    {
        _active = active;
        if (!_disposed)
        {
            _preview?.SetPresentationActive(active);
        }
    }

    /// <summary>Retires the shown preview: native work drains and the file's lease is released.</summary>
    /// <returns>Completion after the controller cleared.</returns>
    internal async ValueTask ClearAsync()
    {
        Forget();
        if (!_disposed && _preview is { } preview)
        {
            await preview.ClearAsync();
        }
    }

    /// <summary>Forgets the tree before its source retires; the preview was cleared before.</summary>
    internal void DetachTree()
    {
        Forget();
        _tree = null;
    }

    /// <summary>Retires the controller and its native resources; a failed retirement is tried again by a later call.</summary>
    /// <returns>Completion after the controller retired.</returns>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _shown = null;
            if (_preview is { } owned)
            {
                owned.PreviewChanged -= OnPreviewChanged;
            }
        }

        if (_preview is { } preview)
        {
            await preview.DisposeAsync();
        }
    }

    /// <summary>Prepares a shown file and reports its visibility groups, unless another file replaced it.</summary>
    /// <param name="shown">The shown file.</param>
    /// <param name="visibility">Visibility overrides, or null for the file's own.</param>
    /// <param name="preserveCamera">Whether the camera stays.</param>
    /// <returns>Completion after the preview was prepared, or at once when the shown file's token is canceled.</returns>
    private async Task LoadAsync(Shown shown, IReadOnlyDictionary<string, bool>? visibility, bool preserveCamera)
    {
        var entry = shown.Entry;
        var wireframe = _wireframe;
        var load = _preview!.LoadPreviewAsync(entry, visibilityOverrides: visibility, preserveCamera: preserveCamera,
            includeLevelObjects: true, xbxSkeletonSelection: entry.XbxSkeletonSelection);
        IReadOnlyList<ModelVisibilityGroup>? groups;
        try
        {
            groups = await load.WaitAsync(shown.Token);
        }
        catch (OperationCanceledException) when (shown.Token.IsCancellationRequested)
        {
            // The next selection supersedes the preparation; its outcome is only observed.
            _ = ObserveAsync(load);
            return;
        }

        if (_disposed || !ReferenceEquals(_shown, shown))
        {
            return;
        }

        if (FilesModelViewing.IsWorldzoneRoute(Viewer, entry.IsPlacedLevel, wireframe))
        {
            shown.Row.WorldzoneRoute = true;
        }

        GroupsChanged?.Invoke(this, new FilesModelGroups(entry, groups));
    }

    /// <summary>Hands a node back to the Files preview after the current request returned.</summary>
    /// <param name="node">The declined node.</param>
    private void Decline(BrowseNode node)
    {
        Forget();
        _scene.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                Declined?.Invoke(this, node);
            }
        });
    }

    /// <summary>Forgets the shown file and tells the Display pane.</summary>
    private void Forget()
    {
        if (_shown is null)
        {
            return;
        }

        _shown = null;
        EntryChanged?.Invoke(this, null);
        ViewerChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Shows the viewer the controller published and hides the others, as Levels does; while the controller adopts
    ///     a new presentation it owns their visibility. The native scene view also shows while it carries the message
    ///     of a file that has no picture. The level settings show with the level viewers.
    /// </summary>
    /// <param name="sender">The controller.</param>
    /// <param name="args">Unused.</param>
    private void OnPreviewChanged(object? sender, EventArgs args)
    {
        if (_disposed || _preview is not { } preview)
        {
            return;
        }

        var world = preview.IsWorldPreview;
        if (!preview.IsAdoptingPresentation)
        {
            var mesh = preview.IsNativeMeshPreview || preview.ShowsNativeMessage;
            _web.Visibility = world || mesh ? Visibility.Collapsed : Visibility.Visible;
            _scene.Visibility = mesh ? Visibility.Visible : Visibility.Collapsed;
            _level.Visibility = world ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_settings is { } settings)
        {
            settings.Visibility = world ? Visibility.Visible : Visibility.Collapsed;
        }

        ViewerChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Brings the browser back when the shown file is picked in the native view.</summary>
    /// <param name="entry">The row the native view revalidated.</param>
    private void Reveal(MeshFileEntry entry)
    {
        if (!_disposed && _shown is { } shown && ReferenceEquals(shown.Entry, entry))
        {
            _reveal?.Invoke();
        }
    }

    /// <summary>Runs the Models scanner on a worker and releases the lease that kept the file readable.</summary>
    /// <param name="row">The file's row record.</param>
    /// <param name="lease">The lease of the row's lifetime, released when the scan ends.</param>
    /// <param name="token">Cancels the scan.</param>
    /// <returns>The Models row, or null when the scanner declined the file.</returns>
    private static async Task<MeshFileEntry?> ScanAsync(FilesModelRow row, MediaInputLease lease,
        CancellationToken token)
    {
        try
        {
            return await Task.Run(() => row.Scan(token), token);
        }
        finally
        {
            await lease.DisposeAsync();
        }
    }

    /// <summary>Observes a superseded scan or preparation; failures were reported or decline the file.</summary>
    /// <param name="load">The preparation.</param>
    /// <returns>Completion after it ended.</returns>
    private static async Task ObserveAsync(Task load)
    {
        try
        {
            await load;
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Files 3D preview preparation failed: {0}", error);
        }
    }

    /// <summary>The shown file: its row, its scan record and the token of its selection.</summary>
    /// <param name="Entry">The Models row.</param>
    /// <param name="Row">The file's row record.</param>
    /// <param name="Token">Live while the file is shown.</param>
    private sealed record Shown(MeshFileEntry Entry, FilesModelRow Row, CancellationToken Token);
}

/// <summary>The visibility groups of a prepared preview.</summary>
/// <param name="Entry">The file's Models row.</param>
/// <param name="Groups">Its visibility groups, or null when the preview reported none.</param>
internal sealed record FilesModelGroups(MeshFileEntry Entry, IReadOnlyList<ModelVisibilityGroup>? Groups);
