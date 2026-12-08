// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     Where Files is inside the opened source: Shared's location and activation over the Files tree, shown in
///     Shared's location bar with Up, Alt+Up and Include subfolders. Entering and going up report the new level, with
///     the level just left to select after Up. An archive is opened in place before it is entered, and a container
///     file (a PSX, a texture bank) has its members listed, off the UI thread; a newer activation, Up, leaving the tab
///     or closing the source cancels the open.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesNavigation : IDisposable
{
    private readonly BrowserLocationBar _bar;
    private BrowserActivator<BrowseNode>? _activator;
    private bool _disposed;
    private BrowserLocation<BrowseNode>? _location;

    /// <summary>Follows the bar's Up and Include subfolders.</summary>
    /// <param name="bar">The Files location bar.</param>
    internal FilesNavigation(BrowserLocationBar bar)
    {
        _bar = bar;
        bar.UpRequested += OnUpRequested;
        bar.IncludeSubfoldersChanged += OnIncludeSubfoldersChanged;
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

    /// <summary>The level shown, or null without a tree.</summary>
    internal BrowseNode? Current => _location?.Current;

    /// <summary>The Include subfolders choice shown by the bar; setting it raises no event.</summary>
    internal bool IncludeSubfolders
    {
        get => _bar.IncludeSubfolders;
        set => _bar.IncludeSubfolders = value;
    }

    /// <summary>Uses the window's language for the bar and limits Alt+Up to the browser column.</summary>
    /// <param name="localization">The window's language owner.</param>
    /// <param name="acceleratorScope">The browser column.</param>
    internal void Initialize(LocalizationController localization, UIElement acceleratorScope)
    {
        _bar.Initialize(localization);
        _bar.AcceleratorScope = acceleratorScope;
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

    /// <summary>Forgets the tree and empties the bar; an open in progress is canceled.</summary>
    internal void Detach()
    {
        _activator?.Dispose();
        _activator = null;
        _location = null;
        _bar.Location = string.Empty;
        _bar.CanGoUp = false;
        _bar.UpDestination = null;
        _bar.IncludeSubfoldersVisible = false;
    }

    /// <summary>
    ///     Carries out a double-click, double-tap or Enter: a loaded level is entered and reported; an archive, or a
    ///     file whose name is an archive name, is opened first and entered when it opens; a container file has its
    ///     members listed and is entered when it has two or more (Declined otherwise, with the reason on the node);
    ///     anything else does nothing until media plays (steps 8 and 9).
    /// </summary>
    /// <param name="node">The activated node.</param>
    /// <returns>What happened; Superseded when a newer activation, Up or a cancel came first.</returns>
    internal async Task<BrowserActivationOutcome> ActivateAsync(BrowseNode node)
    {
        if (_disposed || _activator is not { } activator || _location is not { } location || !location.Contains(node))
        {
            return BrowserActivationOutcome.None;
        }

        var outcome = await activator.ActivateAsync(node);
        if (outcome == BrowserActivationOutcome.Entered && ReferenceEquals(_location, location))
        {
            Show();
            LevelChanged?.Invoke(this, new FilesLevelChange(location.Current, null));
        }

        return outcome;
    }

    /// <summary>Stops following the bar and cancels any open in progress.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bar.UpRequested -= OnUpRequested;
        _bar.IncludeSubfoldersChanged -= OnIncludeSubfoldersChanged;
        _activator?.Dispose();
        _activator = null;
        _location = null;
    }

    /// <summary>
    ///     The activator's open step: reports the node and its progress, opens it in the tree as an archive, and lists
    ///     its members when it is a container file; a file whose archive open only showed it is no archive is listed
    ///     as a container next.
    /// </summary>
    /// <param name="tree">The tree the activator was made for.</param>
    /// <param name="node">The archive or container node.</param>
    /// <param name="token">Canceled by a newer activation, Up, <see cref="CancelOpen" /> or disposal.</param>
    /// <returns>Completion once the node is loaded or failed.</returns>
    private async Task OpenAsync(BrowseTree tree, BrowseNode node, CancellationToken token)
    {
        Opening?.Invoke(this, node.Name);
        if (BrowseNavigation.OpensAsArchive(node))
        {
            // Made on the UI thread, so reports arrive there; a report after the open ended is dropped.
            var progress = new Progress<string>(text =>
            {
                if (!_disposed && ReferenceEquals(_activator?.Opening, node))
                {
                    Opening?.Invoke(this, text);
                }
            });
            await tree.EnterArchiveAsync(node, progress, token);
        }

        if (BrowseNavigation.OpensAsContainer(node))
        {
            await tree.Members.LoadAsync(node, token);
        }
    }

    /// <summary>Shows the path, the Up offer and whether Include subfolders applies at the level shown.</summary>
    private void Show()
    {
        if (_location is not { } location)
        {
            return;
        }

        _bar.ShowLocation(location);
        _bar.IncludeSubfoldersVisible = FilesListing.HasSubfolder(location.Current);
    }

    /// <summary>Goes up one level and reports the parent with the level left to select.</summary>
    /// <param name="sender">The bar.</param>
    /// <param name="args">Unused.</param>
    private void OnUpRequested(object? sender, EventArgs args)
    {
        if (_disposed || _location is not { } location || location.GoUp() is not { } left)
        {
            return;
        }

        Show();
        LevelChanged?.Invoke(this, new FilesLevelChange(location.Current, left));
    }

    /// <summary>Forwards the person's Include subfolders change.</summary>
    /// <param name="sender">The bar.</param>
    /// <param name="args">Unused.</param>
    private void OnIncludeSubfoldersChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            IncludeSubfoldersChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
