// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The Files table's column headers as sort buttons. Files owns its sort, as BMT's asset gallery does: the
///     buttons carry no SortProperty, because Shared's table sort reads every row's tile on the UI thread, and the
///     Files rows are made lazily. A click sorts by the column, a second click reverses it; the sorted column shows
///     an arrow and says its direction to assistive technology.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesSortHeader : IDisposable
{
    private const string AscendingMark = " ▲";
    private const string DescendingMark = " ▼";

    private readonly (Button Button, FilesSortColumn Column, string LabelKey)[] _headers;
    private bool _disposed;
    private LocalizationController? _localization;

    /// <summary>Attaches the four header buttons.</summary>
    /// <param name="name">The Name column's button.</param>
    /// <param name="type">The Type column's button.</param>
    /// <param name="size">The Size column's button.</param>
    /// <param name="folder">The Folder column's button.</param>
    /// <exception cref="ArgumentNullException">A button is null.</exception>
    internal FilesSortHeader(Button name, Button type, Button size, Button folder)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(size);
        ArgumentNullException.ThrowIfNull(folder);
        _headers =
        [
            (name, FilesSortColumn.Name, "UI.FileName"), (type, FilesSortColumn.Type, "Files.Column.Type"),
            (size, FilesSortColumn.Size, "UI.Size"), (folder, FilesSortColumn.Folder, "UI.Folder")
        ];
        foreach (var header in _headers)
        {
            header.Button.Click += OnClick;
        }
    }

    /// <summary>Raised when a click changed the sort.</summary>
    internal event EventHandler? Changed;

    /// <summary>The sorted column and direction; no column until a header is clicked.</summary>
    internal FilesSort Sort { get; private set; }

    /// <summary>Shows the header texts in the window's language.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }

        _localization = localization;
        Show();
    }

    /// <summary>Detaches the buttons.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var header in _headers)
        {
            header.Button.Click -= OnClick;
        }
    }

    /// <summary>Sorts by the clicked column, or reverses it when it is the sorted one.</summary>
    /// <param name="sender">A header button.</param>
    /// <param name="args">Unused.</param>
    private void OnClick(object sender, RoutedEventArgs args)
    {
        foreach (var header in _headers)
        {
            if (ReferenceEquals(header.Button, sender))
            {
                Sort = Sort.Clicked(header.Column);
                Show();
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }
        }
    }

    /// <summary>Binds each header's text, arrow and spoken direction in the window's live language.</summary>
    private void Show()
    {
        if (_localization is not { } localization)
        {
            return;
        }

        foreach (var (button, column, labelKey) in _headers)
        {
            var active = Sort.Column == column;
            var mark = !active ? string.Empty : Sort.Descending ? DescendingMark : AscendingMark;
            var helpKey = !active ? "Files.Sort.Help.None"
                : Sort.Descending ? "Files.Sort.Help.Descending"
                : "Files.Sort.Help.Ascending";
            localization.Bind(button, ContentControl.ContentProperty, catalog => catalog.GetString(labelKey) + mark);
            localization.Bind(button, AutomationProperties.NameProperty, labelKey);
            localization.Bind(button, AutomationProperties.HelpTextProperty,
                catalog => catalog.Format(helpKey, catalog.GetString(labelKey)));
            localization.Bind(button, ToolTipService.ToolTipProperty,
                catalog => catalog.Format(helpKey, catalog.GetString(labelKey)));
        }
    }
}
