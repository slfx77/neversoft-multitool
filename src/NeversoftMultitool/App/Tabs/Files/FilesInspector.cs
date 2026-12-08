// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     The Files viewer panels: Details always and Display while a model or level is shown, as tabs in a Properties
///     expander under the preview, closed at first so the picture has the pane (plan A.3.1: Details becomes an expander
///     under the preview, as AWE Files does, until the mock-ups place it), and the Render page on the asset layout's
///     rail while a 3D view is up (owner, December 7: Save image and the render settings go on a Render rail page shown
///     only with a 3D view). While the Render page is open the picture stays above it, as BMT keeps the previewed movie
///     above Extraction settings (Shared <see cref="AssetBrowserLayout.ShowPreviewWithPage" />): Save image captures
///     and the camera moves the view on screen, so the view must stay there. The chosen tab stays chosen from one model
///     to the next; when Display goes, Details is shown, and when Render goes while it is open, the rail opens Preview.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesInspector : IDisposable
{
    /// <summary>The expander's row while open: the panels' share of the preview, so long Details scroll.</summary>
    private static readonly GridLength OpenRowHeight = new(0.8, GridUnitType.Star);

    private readonly ResponsiveSelectorBar _bar;
    private readonly SelectorBarItem _details;
    private readonly UIElement _detailsPane;
    private readonly SelectorBarItem _display;
    private readonly UIElement _displayPane;
    private readonly AssetBrowserLayout _layout;
    private readonly Expander _properties;
    private readonly RowDefinition _propertiesRow;
    private readonly PanelRailPage _render;
    private bool _disposed;
    private bool _viewerPanels = true;

    /// <summary>Attaches the tabs, their panes and the Render page; Display and Render are removed until a model is shown.</summary>
    /// <param name="bar">The tab bar in the Properties expander, which declares both items.</param>
    /// <param name="details">The Details item.</param>
    /// <param name="display">The Display item.</param>
    /// <param name="detailsPane">The Details pane.</param>
    /// <param name="displayPane">The Display pane.</param>
    /// <param name="properties">The Properties expander under the preview, holding the tabs and their panes.</param>
    /// <param name="propertiesRow">The expander's row: as tall as the closed expander, a share when open.</param>
    /// <param name="layout">The asset layout, whose rail declares the Render page.</param>
    /// <param name="render">The Render rail page.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesInspector(ResponsiveSelectorBar bar, SelectorBarItem details, SelectorBarItem display,
        UIElement detailsPane, UIElement displayPane, Expander properties, RowDefinition propertiesRow,
        AssetBrowserLayout layout, PanelRailPage render)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(detailsPane);
        ArgumentNullException.ThrowIfNull(displayPane);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(propertiesRow);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(render);
        _bar = bar;
        _details = details;
        _display = display;
        _detailsPane = detailsPane;
        _displayPane = displayPane;
        _properties = properties;
        _propertiesRow = propertiesRow;
        _layout = layout;
        _render = render;
        bar.SelectionChanged += OnSelectionChanged;
        properties.Expanding += OnPropertiesExpanding;
        properties.Collapsed += OnPropertiesCollapsed;
        layout.RailPageChanged += OnRailPageChanged;
        _propertiesRow.Height = properties.IsExpanded ? OpenRowHeight : GridLength.Auto;
        SetViewerPanels(false);
    }

    /// <summary>Adds Display and the Render page while a model or level is shown, and removes them otherwise.</summary>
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
            _bar.Items.Insert(_bar.Items.IndexOf(_details) + 1, _display);
            _layout.RailPages.Add(_render);
        }
        else
        {
            if (!ReferenceEquals(_bar.SelectedItem, _details))
            {
                _bar.SelectedItem = _details;
            }

            _bar.Items.Remove(_display);
            // Removing the open page opens Preview.
            _layout.RailPages.Remove(_render);
        }

        Apply();
    }

    /// <summary>Stops following the tab bar, the expander and the rail.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bar.SelectionChanged -= OnSelectionChanged;
        _properties.Expanding -= OnPropertiesExpanding;
        _properties.Collapsed -= OnPropertiesCollapsed;
        _layout.RailPageChanged -= OnRailPageChanged;
    }

    /// <summary>
    ///     Keeps the picture above the Render page while that page is open, and lets any other page fill the pane alone.
    ///     The rail raises this for every page change, including the change to Preview when Render is removed while open.
    /// </summary>
    /// <param name="sender">The asset layout.</param>
    /// <param name="args">Unused.</param>
    private void OnRailPageChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            _layout.ShowPreviewWithPage(ReferenceEquals(_layout.OpenRailPage, _render));
        }
    }

    /// <summary>Shows the chosen tab's pane.</summary>
    /// <param name="sender">The tab bar.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => Apply();

    /// <summary>Gives the opening expander its share of the preview, so its panes scroll within it.</summary>
    /// <param name="sender">The expander.</param>
    /// <param name="args">Unused.</param>
    private void OnPropertiesExpanding(Expander sender, ExpanderExpandingEventArgs args) =>
        _propertiesRow.Height = OpenRowHeight;

    /// <summary>Gives the picture the pane again once the expander closed.</summary>
    /// <param name="sender">The expander.</param>
    /// <param name="args">Unused.</param>
    private void OnPropertiesCollapsed(Expander sender, ExpanderCollapsedEventArgs args) =>
        _propertiesRow.Height = GridLength.Auto;

    /// <summary>Shows exactly the pane of the chosen tab; Details when none is chosen.</summary>
    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        var display = ReferenceEquals(_bar.SelectedItem, _display);
        _displayPane.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        _detailsPane.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
    }
}
