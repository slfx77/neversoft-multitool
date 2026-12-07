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
///     <see cref="FilesPreviewRouting" />. Step 2 has the placeholder and Contents (text and hex); a node routed to a
///     picture, player or 3D view shows Contents until those surfaces arrive (steps 5, 7, 8 and 9).
/// </summary>
/// <remarks>Use on the UI thread. Only the newest selection is prepared; Contents retires its reader when hidden.</remarks>
internal sealed class FilesPreviewHost : IAsyncDisposable
{
    private const string ContentsId = "contents";
    private const string PlaceholderId = "placeholder";

    private readonly AssetContentView _contents;
    private readonly StructuredDetailsView _details;
    private readonly TextBlock _placeholder;
    private readonly PreviewSurfaceSwitch<UIElement> _surfaces;
    private Task? _disposal;
    private bool _disposed;
    private LocalizationController? _localization;

    /// <summary>Registers the surfaces; the placeholder shows until a source is listed.</summary>
    /// <param name="placeholder">The placeholder text.</param>
    /// <param name="contents">The Contents view.</param>
    /// <param name="details">The Details view.</param>
    internal FilesPreviewHost(TextBlock placeholder, AssetContentView contents, StructuredDetailsView details)
    {
        _placeholder = placeholder;
        _contents = contents;
        _details = details;
        _surfaces = new PreviewSurfaceSwitch<UIElement>(static (surface, visible) =>
            surface.Visibility = visible ? Visibility.Visible : Visibility.Collapsed);
        _surfaces.Add(PlaceholderId, placeholder);
        _surfaces.Add(ContentsId, contents, () => new ValueTask(_contents.ClearAsync()));
        _surfaces.Failed += OnFailed;
        _contents.Failed += OnFailed;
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
        _contents.Initialize(localization, "Files.Preview.Contents");
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_details, localization);
        _ = ShowNothingAsync();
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
        var lifetime = tree.Snapshot.CancellationToken;
        if (FilesPreviewRouting.Select(node) == FilesPreviewSurface.Placeholder)
        {
            return ShowPlaceholderAsync(Placeholder(node), lifetime);
        }

        return _surfaces.ShowAsync(ContentsId, token => PrepareContentsAsync(node, tree, token), lifetime);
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
