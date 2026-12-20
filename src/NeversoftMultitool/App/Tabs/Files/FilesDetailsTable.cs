// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Tables;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>Connects the shared file table and sort menu to the lazy Files listing.</summary>
internal sealed class FilesDetailsTable : IDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly AssetDetailsTable _table;
    private readonly List<(string Id, string CaptionKey)> _columns =
        [("name", "Files.Details.Name"), ("details", "Files.Column.Type"), ("size", "UI.Size")];
    private TableSort _sort = TableSort.None;
    private LocalizationController? _localization;
    private Button? _sortButton;

    /// <summary>Creates the table before the results pane takes ownership of its host.</summary>
    /// <param name="gallery">The gallery shared between Details and Thumbnails.</param>
    internal FilesDetailsTable(ThumbnailGallery gallery)
    {
        _gallery = gallery;
        _table = new AssetDetailsTable(gallery, Arrange);
        gallery.UseExploreTiles();
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ViewModeChanged += OnViewModeChanged;
        ApplyRowStyle();
    }

    /// <summary>The shared host for aligned headers, scrolling, column resizing and cell copying.</summary>
    internal Grid Host => _table.Host;

    /// <summary>The order to apply to nodes before realizing any tiles.</summary>
    internal FilesSort Sort => FilesSort.FromTable(_sort);

    /// <summary>Raised for both header clicks and toolbar commands.</summary>
    internal event EventHandler? Changed;

    /// <summary>Offers the existing type and folder sorts in either view, including at narrow widths.</summary>
    /// <param name="localization">The window's live catalog.</param>
    /// <param name="button">The Sort command in the results toolbar.</param>
    internal void Initialize(LocalizationController localization, Button button)
    {
        _localization = localization;
        _sortButton = button;
        AutomationProperties.SetAutomationId(button, "Files.Sort");
        localization.Bind(button, AutomationProperties.NameProperty, "Browser.Sort");
        localization.Bind(button, ToolTipService.ToolTipProperty, "Browser.Sort");
        button.Flyout = BrowserSortMenu.Create(localization, "Files", _columns, () => _sort, Arrange);
        button.Visibility = Visibility.Visible;
    }

    /// <summary>The shared menu reads the available columns each time it opens.</summary>
    /// <param name="available">Whether the listing includes paths below the current folder.</param>
    internal void ShowFolderSort(bool available)
    {
        if (available == (_columns[^1].Id == "folder"))
        {
            return;
        }
        if (available)
        {
            _columns.Add(("folder", "UI.Folder"));
        }
        else
        {
            _columns.RemoveAt(_columns.Count - 1);
            if (_sort.ColumnId == "folder")
            {
                _sort = TableSort.None;
            }
        }
    }

    /// <summary>Updates captions and spoken sort directions without reloading the gallery.</summary>
    internal void RefreshHeaders()
    {
        if (_localization is not { } localization)
        {
            return;
        }

        var catalog = localization.Language.Catalog;
        _table.RefreshHeaders(catalog.GetString("Files.Details.Name"), catalog.GetString("Files.Panel.Details"),
            catalog.GetString("UI.Size"), _sort);
        if (_gallery.ListHeader is not Grid header)
        {
            return;
        }

        foreach (var button in header.Children.OfType<Button>())
        {
            var label = button.Tag switch
            {
                "name" => "Files.Details.Name",
                "details" => "Files.Panel.Details",
                "size" => "UI.Size",
                _ => null
            };
            if (label is null)
            {
                continue;
            }

            var help = !Equals(button.Tag, _sort.ColumnId) ? "Files.Sort.Help.None"
                : _sort.Ascending ? "Files.Sort.Help.Ascending" : "Files.Sort.Help.Descending";
            var caption = catalog.GetString(label);
            var description = catalog.Format(help, button.Tag is "details" ? catalog.GetString("Files.Column.Type") : caption);
            AutomationProperties.SetName(button, caption);
            AutomationProperties.SetHelpText(button, description);
            ToolTipService.SetToolTip(button, description);
        }
    }

    private void Arrange(TableSort sort)
    {
        _sort = sort;
        RefreshHeaders();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewModeChanged(object? sender, EventArgs args) => ApplyRowStyle();

    private void ApplyRowStyle()
    {
        // The gallery reapplies its card containers before raising ViewModeChanged.
        if (_gallery.ViewMode == BrowserViewMode.List)
        {
            _gallery.ItemsView.ItemContainerStyle = (Style)Application.Current.Resources["WorkspaceRowContainerStyle"];
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gallery.ViewModeChanged -= OnViewModeChanged;
        if (_sortButton is { } button)
        {
            button.Flyout = null;
            _sortButton = null;
        }
        _localization = null;
        _table.Dispose();
    }
}
