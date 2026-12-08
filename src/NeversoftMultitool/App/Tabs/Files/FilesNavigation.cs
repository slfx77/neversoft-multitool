// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool;

/// <summary>
///     Where Files is inside the opened source: Shared's location and activation over the Files tree, and BMT's Include
///     subfolders box beside the gallery's count. Entering and going up report the new level, with the row to select
///     there: the level just left after Up, or the file picked in the tree. Up one level itself is the tree column's
///     (<see cref="FilesTreeColumn" />). An archive is opened in place before it is entered, and a container file (a
///     PSX, a texture bank) has its members listed, off the UI thread; a newer activation, Up, leaving the tab or
///     closing the source cancels the open.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesNavigation : IDisposable
{
    private readonly CheckBox _includeSubfolders;
    private BrowserActivator<BrowseNode>? _activator;
    private bool _disposed;
    private BrowserLocation<BrowseNode>? _location;

    /// <summary>Follows the person's clicks on Include subfolders.</summary>
    /// <param name="includeSubfolders">The gallery's Include subfolders box, hidden until a level has a subfolder.</param>
    internal FilesNavigation(CheckBox includeSubfolders)
    {
        _includeSubfolders = includeSubfolders;
        includeSubfolders.Click += OnIncludeSubfoldersClick;
    }

    /// <summary>Raised after entering a level or going up.</summary>
    internal event EventHandler<FilesLevelChange>? LevelChanged;

    /// <summary>Raised when the person changes Include subfolders.</summary>
    internal event EventHandler? IncludeSubfoldersChanged;

    /// <summary>
    ///     Raised when an archive starts opening, with its name, and while it opens, with the nested archive being
    ///     opened ("CD.WAD::pre/Ap.pre"); only for the open still in progress.
    /// </summary>
    internal event EventHandler<string>? Opening;

    /// <summary>Whether an archive is being opened.</summary>
    internal bool IsOpening => _activator?.Opening is not null;

    /// <summary>The node an activation is opening now, or null.</summary>
    internal BrowseNode? OpeningNode => _activator?.Opening;

    /// <summary>The level shown, or null without a tree.</summary>
    internal BrowseNode? Current => _location?.Current;

    /// <summary>The Include subfolders choice shown by the box; setting it raises no event. On until a choice is read.</summary>
    internal bool IncludeSubfolders
    {
        get => _includeSubfolders.IsChecked == true;
        set => _includeSubfolders.IsChecked = value;
    }

    /// <summary>
    ///     The open step without entering: opens an archive in the tree, or lists a container file's members; a file
    ///     whose archive open only showed it is no archive is listed as a container next. Opening a tree row uses it
    ///     directly; an activation runs it before entering.
    /// </summary>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="node">An archive or container node.</param>
    /// <param name="progress">Receives the nested archive being opened, or null.</param>
    /// <param name="token">Stops the open; the node can be opened again.</param>
    /// <returns>Completion once the node is loaded or failed.</returns>
    /// <exception cref="OperationCanceledException">The open was canceled, superseded or its tree closed.</exception>
    internal static async Task LoadAsync(BrowseTree tree, BrowseNode node, IProgress<string>? progress,
        CancellationToken token)
    {
        if (BrowseNavigation.OpensAsArchive(node))
        {
            await tree.EnterArchiveAsync(node, progress, token);
        }

        if (BrowseNavigation.OpensAsContainer(node))
        {
            await tree.Members.LoadAsync(node, token);
        }
    }

    /// <summary>Starts at a new tree's root.</summary>
    /// <param name="tree">The tree of the opened source.</param>
    internal void Attach(BrowseTree tree)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Detach();
        _location = BrowseNavigation.CreateLocation(tree.Root);
        _activator = BrowseNavigation.CreateActivator(_location, (node, token) => OpenAsync(tree, node, token));
        Show();
    }

    /// <summary>Cancels an archive open in progress, for example when Files is no longer shown; it can be opened again.</summary>
    internal void CancelOpen() => _activator?.Cancel();

    /// <summary>Forgets the tree and hides Include subfolders; an open in progress is canceled.</summary>
    internal void Detach()
    {
        _activator?.Dispose();
        _activator = null;
        _location = null;
        _includeSubfolders.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    ///     Carries out a double-click, double-tap or Enter, or a pick in the tree: a loaded level is entered and
    ///     reported; an archive, or a file whose name is an archive name, is opened first and entered when it opens; a
    ///     container file has its members listed and is entered when it has two or more (Declined otherwise, with the
    ///     reason on the node); anything else does nothing until media plays (steps 8 and 9).
    /// </summary>
    /// <param name="node">The activated node.</param>
    /// <param name="select">The row to select in the entered level, such as the file picked in the tree; or null.</param>
    /// <returns>What happened; Superseded when a newer activation, Up or a cancel came first.</returns>
    internal async Task<BrowserActivationOutcome> ActivateAsync(BrowseNode node, BrowseNode? select = null)
    {
        if (_disposed || _activator is not { } activator || _location is not { } location || !location.Contains(node))
        {
            return BrowserActivationOutcome.None;
        }

        var outcome = await activator.ActivateAsync(node);
        if (outcome == BrowserActivationOutcome.Entered && ReferenceEquals(_location, location))
        {
            Show();
            LevelChanged?.Invoke(this, new FilesLevelChange(location.Current, select));
        }

        return outcome;
    }

    /// <summary>Goes up one level, as the tree's Up one level and Alt+Up ask, and reports the parent with the level left to select.</summary>
    /// <returns>False at the root of what was opened, or without a tree.</returns>
    internal bool GoUp()
    {
        if (_disposed || _location is not { } location || location.GoUp() is not { } left)
        {
            return false;
        }

        Show();
        LevelChanged?.Invoke(this, new FilesLevelChange(location.Current, left));
        return true;
    }

    /// <summary>Stops following the box and cancels any open in progress.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _includeSubfolders.Click -= OnIncludeSubfoldersClick;
        _activator?.Dispose();
        _activator = null;
        _location = null;
    }

    /// <summary>
    ///     The activator's open step: reports the node and its progress, then opens or lists it
    ///     (<see cref="LoadAsync" />).
    /// </summary>
    /// <param name="tree">The tree the activator was made for.</param>
    /// <param name="node">The archive or container node.</param>
    /// <param name="token">Canceled by a newer activation, Up, <see cref="CancelOpen" /> or disposal.</param>
    /// <returns>Completion once the node is loaded or failed.</returns>
    private Task OpenAsync(BrowseTree tree, BrowseNode node, CancellationToken token)
    {
        Opening?.Invoke(this, node.Name);
        // Made on the UI thread, so reports arrive there; a report after the open ended is dropped.
        var progress = new Progress<string>(text =>
        {
            if (!_disposed && ReferenceEquals(_activator?.Opening, node))
            {
                Opening?.Invoke(this, text);
            }
        });
        return LoadAsync(tree, node, progress, token);
    }

    /// <summary>Shows Include subfolders where it applies: at a level with a folder child (BMT's rule).</summary>
    private void Show()
    {
        if (_location is { } location)
        {
            _includeSubfolders.Visibility = FilesListing.HasSubfolder(location.Current)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    /// <summary>Forwards the person's Include subfolders change.</summary>
    /// <param name="sender">The box.</param>
    /// <param name="args">Unused.</param>
    private void OnIncludeSubfoldersClick(object sender, RoutedEventArgs args)
    {
        if (!_disposed)
        {
            IncludeSubfoldersChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
