// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool;

/// <summary>
///     What activating a node does in Files, whoever asks: a gallery row's double-click, double-tap or Enter, the tree's
///     Open archive, and a pick in the tree, which names the file to select in the entered level. A folder is entered; an
///     archive is opened in place, or a container's members are listed, and it is entered. An archive that does not open
///     shows its new kind and the reason, and is previewed again as the file it is; a texture or model whose archive name
///     did not open, and a container with fewer than two members, stay as they were, without a note. While an archive
///     opens, "Opening x..." stands in for the gallery's count.
/// </summary>
/// <remarks>Use on the UI thread. Only the tree being shown is acted on; a replaced source's outcome is left alone.</remarks>
internal sealed class FilesActivation
{
    private readonly FilesBrowserPresentation _browser;
    private readonly Func<BrowseNode, bool> _isFocused;
    private readonly FilesNavigation _navigation;
    private readonly FilesPreviewHost _preview;
    private readonly FilesStatusReport _reports;
    private readonly Func<BrowseTree?> _tree;
    private bool _stopped;

    /// <summary>Follows the navigation's "Opening" reports.</summary>
    /// <param name="navigation">The level shown, its activations and their opens.</param>
    /// <param name="browser">The gallery: its rows, its level and its count line.</param>
    /// <param name="preview">The preview, which shows a failed archive again.</param>
    /// <param name="reports">The window status for unexpected failures.</param>
    /// <param name="tree">The tree shown now, or null between sources.</param>
    /// <param name="isFocused">Whether a node is the gallery row the preview shows.</param>
    internal FilesActivation(FilesNavigation navigation, FilesBrowserPresentation browser, FilesPreviewHost preview,
        FilesStatusReport reports, Func<BrowseTree?> tree, Func<BrowseNode, bool> isFocused)
    {
        _navigation = navigation;
        _browser = browser;
        _preview = preview;
        _reports = reports;
        _tree = tree;
        _isFocused = isFocused;
        navigation.Opening += OnOpening;
    }

    /// <summary>
    ///     Raised after an open that did not enter its node (an archive name that is no archive, a PSX with one texture,
    ///     a failed archive), so the tree takes its expander away.
    /// </summary>
    internal event EventHandler<BrowseNode>? Declined;

    /// <summary>Activates a node and shows the outcome.</summary>
    /// <param name="node">The activated node.</param>
    /// <param name="select">The row to select in the entered level, or null.</param>
    /// <returns>What happened; None after a failure, which is reported. The task never faults.</returns>
    internal async Task<BrowserActivationOutcome> ActivateAsync(BrowseNode node, BrowseNode? select)
    {
        var tree = _tree();
        try
        {
            var outcome = await _navigation.ActivateAsync(node, select);
            if (_stopped || !ReferenceEquals(_tree(), tree))
            {
                // The source was replaced meanwhile; its status belongs to the new listing.
                return outcome;
            }

            if (outcome == BrowserActivationOutcome.Declined && BrowseNavigation.ReportsFailure(node) &&
                node.FailureReason is { } reason)
            {
                await ShowOpenFailureAsync(node, reason);
            }
            else if (outcome == BrowserActivationOutcome.Entered)
            {
                // The entered row may have become an archive; it shows again after Up.
                _browser.RefreshRow(node);
            }
            else if (!_navigation.IsOpening)
            {
                _browser.ShowNote(null);
            }

            if (outcome == BrowserActivationOutcome.Declined && !_stopped && ReferenceEquals(_tree(), tree))
            {
                Declined?.Invoke(this, node);
            }

            return outcome;
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_tree(), tree) && !_navigation.IsOpening)
            {
                _browser.ShowNote(null);
            }

            _reports.Report("Files.Status.PreviewFailed", error.Message);
            return BrowserActivationOutcome.None;
        }
    }

    /// <summary>Stops showing outcomes and "Opening" reports, as the view retires.</summary>
    internal void Stop()
    {
        _stopped = true;
        _navigation.Opening -= OnOpening;
    }

    /// <summary>Shows an archive that did not open: its row and the type options again, the reason, and its preview.</summary>
    /// <param name="node">The node, now Failed with a reason.</param>
    /// <param name="reason">Why it did not open.</param>
    /// <returns>Completion after the level is listed again.</returns>
    private async Task ShowOpenFailureAsync(BrowseNode node, DocumentText reason)
    {
        _browser.RefreshRow(node);
        if (_tree() is not { } tree)
        {
            return;
        }

        if (_navigation.Current is { } level)
        {
            await _browser.ShowLevelAsync(tree, level, null, !ReferenceEquals(level, _browser.Level));
        }

        if (_stopped || !ReferenceEquals(_tree(), tree))
        {
            return;
        }

        _browser.ShowNote(DocumentText.Resource("Files.Status.OpenFailed", node.Name, reason));
        if (_isFocused(node))
        {
            _ = _preview.ShowAsync(node, tree);
        }
    }

    /// <summary>Shows which archive is being opened in place of the count.</summary>
    /// <param name="sender">The navigation.</param>
    /// <param name="name">The archive's name, or the nested archive being opened.</param>
    private void OnOpening(object? sender, string name)
    {
        if (!_stopped)
        {
            _browser.ShowNote(DocumentText.Resource("Files.Status.Opening", name));
        }
    }
}
