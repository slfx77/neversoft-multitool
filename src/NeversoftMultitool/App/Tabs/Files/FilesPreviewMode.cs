// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     The choice below the Files preview between an item's media view (its picture, 3D view or player) and its
///     Contents (text and hex); nothing is fixed above the picture, as in BMT's viewer. The bar is shown only for an
///     item that has both, so a picture file keeps the Contents view it had before Files could draw it. The choice
///     stays for the next items until the person changes it.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesPreviewMode : IDisposable
{
    private readonly ResponsiveSelectorBar _bar;
    private readonly SelectorBarItem _contents;
    private bool _disposed;

    /// <summary>Attaches the bar and its two items; the bar is hidden until an item has both views.</summary>
    /// <param name="bar">The selector below the preview.</param>
    /// <param name="preview">The item that shows the media view; selected at first.</param>
    /// <param name="contents">The item that shows Contents.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesPreviewMode(ResponsiveSelectorBar bar, SelectorBarItem preview, SelectorBarItem contents)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(contents);
        _bar = bar;
        _contents = contents;
        bar.Visibility = Visibility.Collapsed;
        bar.SelectedItem = preview;
        bar.SelectionChanged += OnSelectionChanged;
    }

    /// <summary>Raised when the person chose the other view.</summary>
    internal event EventHandler? Changed;

    /// <summary>Whether Contents is chosen in place of the media view.</summary>
    internal bool ShowsContents => ReferenceEquals(_bar.SelectedItem, _contents);

    /// <summary>Shows the bar for an item that has a media view and Contents, and hides it for every other item.</summary>
    /// <param name="available">Whether the shown item has both views.</param>
    internal void SetAvailable(bool available)
    {
        if (!_disposed)
        {
            _bar.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Detaches the bar.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bar.SelectionChanged -= OnSelectionChanged;
    }

    /// <summary>Forwards the person's choice.</summary>
    /// <param name="sender">The native selector.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_disposed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
