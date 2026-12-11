// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Documents;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The Files preview and Details: exactly one preview surface is visible, chosen by
///     <see cref="FilesPreviewRouting" /> among the placeholder, Contents (text and hex) and the media surfaces
///     registered with <see cref="AddSurface" />: the picture (<see cref="FilesImageSurface" />, step 5), the 3D view
///     (<see cref="FilesModelSurface" />, step 7), the video player and the audio player. A node whose media surface is
///     missing or cannot show it falls through to the next surface its media has, then to Contents; a surface that
///     finds out only while showing a node hands it back (<see cref="Reroute" />). A file that has a media surface and
///     Contents offers both (<see cref="FilesPreviewMode" />).
/// </summary>
/// <remarks>Use on the UI thread. Only the newest selection is prepared; a surface retires what it shows when hidden.</remarks>
internal sealed class FilesPreviewHost : IAsyncDisposable
{
    private const string ContentsId = "contents";
    private const string PlaceholderId = "placeholder";

    private readonly AssetContentView _contents;
    private readonly StructuredDetailsView _details;
    private readonly Dictionary<FilesPreviewSurface, IFilesPreviewSurface> _media = [];
    private readonly FilesPreviewMode _mode;
    private readonly TextBlock _placeholder;
    private readonly PreviewSurfaceSwitch<UIElement> _surfaces;
    private Task? _disposal;
    private bool _disposed;
    private LocalizationController? _localization;
    private (BrowseNode Node, BrowseTree Tree)? _shown;

    /// <summary>Registers the surfaces; the placeholder shows until a source is listed.</summary>
    /// <param name="placeholder">The placeholder text.</param>
    /// <param name="contents">The Contents view.</param>
    /// <param name="details">The Details view.</param>
    /// <param name="mode">The choice between a file's media surface and its Contents; disposed with the host.</param>
    internal FilesPreviewHost(TextBlock placeholder, AssetContentView contents, StructuredDetailsView details,
        FilesPreviewMode mode)
    {
        _placeholder = placeholder;
        _contents = contents;
        _details = details;
        _mode = mode;
        _surfaces = new PreviewSurfaceSwitch<UIElement>(static (surface, visible) =>
            surface.Visibility = visible ? Visibility.Visible : Visibility.Collapsed);
        _surfaces.Add(PlaceholderId, placeholder);
        _surfaces.Add(ContentsId, contents, () => new ValueTask(_contents.ClearAsync()));
        _surfaces.Failed += OnFailed;
        _contents.Failed += OnFailed;
        _mode.Changed += OnModeChanged;
    }

    /// <summary>Raised when a preview could not be prepared or retired.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>Uses the window's language for the surfaces and Details.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }

        _localization = localization;
        _contents.Initialize(localization, "Files.Preview.Contents", alignCommands: true);
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_details, localization);
        _ = ShowNothingAsync();
    }

    /// <summary>
    ///     Registers a media surface for its route. This is where step 7 plugs in the 3D view and steps 8 and 9 the
    ///     player: a surface registered here is shown, retired and hidden by the host like the built-in ones.
    /// </summary>
    /// <param name="surface">A surface for the Image, Model, Media or Audio route; one per route.</param>
    /// <exception cref="ArgumentNullException">The surface is null.</exception>
    /// <exception cref="ArgumentException">The route is not a media route, or a surface serves it already.</exception>
    /// <exception cref="ObjectDisposedException">The host was disposed.</exception>
    internal void AddSurface(IFilesPreviewSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kind = surface.Kind;
        if (kind is not (FilesPreviewSurface.Image or FilesPreviewSurface.Model or FilesPreviewSurface.Media or
            FilesPreviewSurface.Audio))
        {
            throw new ArgumentException("A media surface serves the Image, Model, Media or Audio route.",
                nameof(surface));
        }

        if (_media.ContainsKey(kind))
        {
            throw new ArgumentException("A surface serves this route already.", nameof(surface));
        }

        _surfaces.Add(kind.ToString(), surface.Element, surface.ClearAsync);
        _media.Add(kind, surface);
    }

    /// <summary>Previews a selected node and shows its Details.</summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <returns>Completion after the surface is prepared or replaced by a newer selection.</returns>
    internal Task ShowAsync(BrowseNode node, BrowseTree tree)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        ShowDetails(node, tree);
        _shown = (node, tree);
        return ShowSurfaceAsync(node, tree);
    }

    /// <summary>
    ///     Routes the shown node again after its surface declined it, such as a PSX the Models scanner does not read
    ///     as a model: its surface now says it cannot show it, so the node goes to its next surface, then Contents.
    /// </summary>
    /// <param name="node">The declined node; nothing happens when another node is shown meanwhile.</param>
    internal void Reroute(BrowseNode node)
    {
        if (!_disposed && _shown is { } shown && ReferenceEquals(shown.Node, node))
        {
            _ = ShowSurfaceAsync(shown.Node, shown.Tree);
        }
    }

    /// <summary>Shows the level itself when no row is selected: its name and item count, and its Details.</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <returns>Completion after the placeholder is shown.</returns>
    internal Task ShowLevelAsync(BrowseNode level, BrowseTree tree)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        ShowDetails(level, tree);
        ForgetShown();
        return ShowPlaceholderAsync(Placeholder(level), tree.Snapshot.CancellationToken);
    }

    /// <summary>Retires Contents and Details and shows the empty placeholder.</summary>
    /// <returns>Completion after the reader is retired.</returns>
    internal Task ClearAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _details.Clear();
        ForgetShown();
        return ShowNothingAsync();
    }

    /// <summary>Cancels preparation, retires the visible surface, then the Contents view and Details.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>The placeholder text of a level or an unopened archive.</summary>
    /// <param name="node">The node.</param>
    /// <returns>"name: n items" for a listed level, else "name: kind".</returns>
    private static DocumentText Placeholder(BrowseNode node) =>
        node.IsEnterable && node.ChildState == BrowseChildState.Loaded
            ? DocumentText.Resource("Files.Placeholder.Level", DocumentText.Raw(node.Name), node.Children.Count)
            : DocumentText.Resource("Files.Placeholder.Item", DocumentText.Raw(node.Name), FilesDisplayText.Type(node));

    /// <summary>
    ///     Shows a node on its surface: the first media surface that can show it, unless the person chose Contents
    ///     for a file that has both; else the placeholder or Contents.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <returns>Completion after the surface is prepared or replaced by a newer selection.</returns>
    private Task ShowSurfaceAsync(BrowseNode node, BrowseTree tree)
    {
        var lifetime = tree.Snapshot.CancellationToken;
        var routed = FilesPreviewRouting.Select(node,
            kind => _media.TryGetValue(kind, out var surface) && surface.CanShow(node, tree));
        if (routed == FilesPreviewSurface.Placeholder)
        {
            _mode.SetAvailable(false);
            return ShowPlaceholderAsync(Placeholder(node), lifetime);
        }

        var hasContents = FilesPreviewRouting.HasContents(node);
        if (_media.TryGetValue(routed, out var media))
        {
            _mode.SetAvailable(hasContents);
            if (!hasContents || !_mode.ShowsContents)
            {
                return _surfaces.ShowAsync(routed.ToString(), token => media.ShowAsync(node, tree, token), lifetime);
            }
        }
        else
        {
            _mode.SetAvailable(false);
        }

        return _surfaces.ShowAsync(ContentsId, token => PrepareContentsAsync(node, tree, token), lifetime);
    }

    /// <summary>Forgets the selected node and hides the mode choice, when the level or nothing is shown.</summary>
    private void ForgetShown()
    {
        _shown = null;
        _mode.SetAvailable(false);
    }

    /// <summary>Shows the selected node again on the view the person chose.</summary>
    /// <param name="sender">The mode choice.</param>
    /// <param name="args">Unused.</param>
    private void OnModeChanged(object? sender, EventArgs args)
    {
        if (!_disposed && _shown is { } shown)
        {
            _ = ShowSurfaceAsync(shown.Node, shown.Tree);
        }
    }

    /// <summary>Shows a node's Details; a document of a source that already retired is not shown.</summary>
    /// <param name="node">The node.</param>
    /// <param name="tree">Its tree.</param>
    private void ShowDetails(BrowseNode node, BrowseTree tree)
    {
        var snapshot = tree.Snapshot;
        try
        {
            _details.SetDocument(FilesDetailsDocument.Create(node, snapshot.Source, snapshot.Generation), null,
                snapshot.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            _details.Clear();
        }
    }

    /// <summary>Shows the placeholder with a text.</summary>
    /// <param name="text">The placeholder text.</param>
    /// <param name="lifetime">The source's lifetime.</param>
    /// <returns>Completion after the switch.</returns>
    private Task ShowPlaceholderAsync(DocumentText text, CancellationToken lifetime) =>
        _surfaces.ShowAsync(PlaceholderId, _ =>
        {
            SetPlaceholder(text);
            return Task.CompletedTask;
        }, lifetime);

    /// <summary>Shows the placeholder that asks for a selection.</summary>
    /// <returns>Completion after the switch.</returns>
    private Task ShowNothingAsync() =>
        ShowPlaceholderAsync(DocumentText.Resource("Files.Placeholder.None"), CancellationToken.None);

    /// <summary>Binds the placeholder text in the window's live language.</summary>
    /// <param name="text">The text.</param>
    private void SetPlaceholder(DocumentText text)
    {
        if (_localization is { } localization)
        {
            localization.Bind(_placeholder, TextBlock.TextProperty, text.Resolve);
        }
    }

    /// <summary>Gives the Contents view a reader of the selected file, unless a newer selection replaced it.</summary>
    /// <param name="node">The selected file.</param>
    /// <param name="tree">Its tree.</param>
    /// <param name="token">The selection's token, live while the file is shown.</param>
    /// <returns>Completion after the first page.</returns>
    private async Task PrepareContentsAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        AssetContentReader? reader = null;
        try
        {
            reader = await BrowseContentReaders.CreateAsync(node, tree);
            if (reader is null || token.IsCancellationRequested)
            {
                await _contents.ClearAsync();
                return;
            }

            var transferred = reader;
            reader = null; // The view owns the reader from here, even when it rejects it.
            await _contents.SetReaderAsync(transferred);
        }
        finally
        {
            if (reader is not null)
            {
                await reader.DisposeAsync();
            }
        }
    }

    /// <summary>Forwards a preview failure.</summary>
    /// <param name="sender">The surface switch or the Contents view.</param>
    /// <param name="error">The failure.</param>
    private void OnFailed(object? sender, Exception error) => Failed?.Invoke(this, error);

    /// <summary>Retires the surfaces, then the Contents view and Details.</summary>
    /// <returns>Completion; collected failures are rethrown together.</returns>
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        List<Exception> failures = [];
        try
        {
            await _surfaces.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        _surfaces.Failed -= OnFailed;
        _contents.Failed -= OnFailed;
        _mode.Changed -= OnModeChanged;
        _mode.Dispose();
        try
        {
            await _contents.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            _details.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files preview could not be retired.", failures);
        }
    }
}
