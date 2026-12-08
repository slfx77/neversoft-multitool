// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     The tabs of the Files inspector: Details always, and Display and Render while a model or level is shown, as an
///     inspector item shows only when it applies. The chosen tab stays chosen from one model to the next; when Display
///     and Render go, Details is shown.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesInspector : IDisposable
{
    private readonly ResponsiveSelectorBar _bar;
    private readonly SelectorBarItem _details;
    private readonly UIElement _detailsPane;
    private readonly SelectorBarItem _display;
    private readonly UIElement _displayPane;
    private readonly SelectorBarItem _render;
    private readonly UIElement _renderPane;
    private bool _disposed;
    private bool _viewerPanels = true;

    /// <summary>Attaches the tabs and their panes; Display and Render are removed until a model is shown.</summary>
    /// <param name="bar">The inspector's tab bar, which declares all three items.</param>
    /// <param name="details">The Details item.</param>
    /// <param name="display">The Display item.</param>
    /// <param name="render">The Render item.</param>
    /// <param name="detailsPane">The Details pane.</param>
    /// <param name="displayPane">The Display pane.</param>
    /// <param name="renderPane">The Render pane.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesInspector(ResponsiveSelectorBar bar, SelectorBarItem details, SelectorBarItem display,
        SelectorBarItem render, UIElement detailsPane, UIElement displayPane, UIElement renderPane)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(detailsPane);
        ArgumentNullException.ThrowIfNull(displayPane);
        ArgumentNullException.ThrowIfNull(renderPane);
        _bar = bar;
        _details = details;
        _display = display;
        _render = render;
        _detailsPane = detailsPane;
        _displayPane = displayPane;
        _renderPane = renderPane;
        bar.SelectionChanged += OnSelectionChanged;
        SetViewerPanels(false);
    }

    /// <summary>Adds Display and Render while a model or level is shown, and removes them otherwise.</summary>
    /// <param name="shown">Whether the 3D preview shows a file.</param>
    internal void SetViewerPanels(bool shown)
    {
        if (_disposed || shown == _viewerPanels)
        {
            return;
        }

        _viewerPanels = shown;
        if (shown)
        {
            var at = _bar.Items.IndexOf(_details) + 1;
            _bar.Items.Insert(at, _display);
            _bar.Items.Insert(at + 1, _render);
        }
        else
        {
            if (!ReferenceEquals(_bar.SelectedItem, _details))
            {
                _bar.SelectedItem = _details;
            }

            _bar.Items.Remove(_display);
            _bar.Items.Remove(_render);
        }

        Apply();
    }

    /// <summary>Stops following the tab bar.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bar.SelectionChanged -= OnSelectionChanged;
    }

    /// <summary>Shows the chosen tab's pane.</summary>
    /// <param name="sender">The tab bar.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => Apply();

    /// <summary>Shows exactly the pane of the chosen tab; Details when none is chosen.</summary>
    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        var selected = _bar.SelectedItem;
        _displayPane.Visibility = ReferenceEquals(selected, _display) ? Visibility.Visible : Visibility.Collapsed;
        _renderPane.Visibility = ReferenceEquals(selected, _render) ? Visibility.Visible : Visibility.Collapsed;
        _detailsPane.Visibility = _displayPane.Visibility == Visibility.Collapsed &&
                                  _renderPane.Visibility == Visibility.Collapsed
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
