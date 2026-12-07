// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NeversoftMultitool;

/// <summary>
///     The Folder column of the Files table, shown only while subfolder files are listed (the BMT rule). Hidden, it
///     takes no width: its header column is collapsed (MaxWidth 0), which Shared's table copies into every row.
/// </summary>
internal sealed class FilesFolderColumn
{
    private readonly ColumnDefinition _column;
    private readonly UIElement _header;
    private readonly double _maximumWidth;
    private readonly double _minimumWidth;

    /// <summary>Keeps the column's authored bounds and hides it until a listing shows subfolder files.</summary>
    /// <param name="column">The Folder column of the table header.</param>
    /// <param name="header">The Folder column's sort button.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesFolderColumn(ColumnDefinition column, UIElement header)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(header);
        _column = column;
        _header = header;
        _minimumWidth = column.MinWidth;
        _maximumWidth = column.MaxWidth;
        Show(false);
    }

    /// <summary>Shows the column with its authored bounds, or collapses it to no width.</summary>
    /// <param name="visible">Whether subfolder files are listed.</param>
    internal void Show(bool visible)
    {
        _header.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _column.MinWidth = visible ? _minimumWidth : 0;
        _column.MaxWidth = visible ? _maximumWidth : 0;
    }
}
