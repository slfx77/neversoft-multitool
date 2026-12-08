// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>A column the Files table sorts by.</summary>
internal enum FilesSortColumn
{
    /// <summary>No column: rows stay in listing order (folders first, then natural name order).</summary>
    None,

    /// <summary>The Name column, in natural order without case.</summary>
    Name,

    /// <summary>The Type column, by its text in the window's language.</summary>
    Type,

    /// <summary>The Size column, by bytes; a level or an unknown length sorts first.</summary>
    Size,

    /// <summary>The Folder column, by the row's folder below the level.</summary>
    Folder
}

/// <summary>The Files table's sort: one column and a direction.</summary>
/// <param name="Column">The sorted column, or None for the listing order.</param>
/// <param name="Descending">Whether the column's order is reversed; rows that compare equal keep listing order.</param>
internal readonly record struct FilesSort(FilesSortColumn Column, bool Descending)
{
    /// <summary>The sort after a click on a column header: ascending first, then the other direction on each click.</summary>
    /// <param name="column">The clicked column.</param>
    /// <returns>The clicked column ascending, or its other direction when it is already the sorted column.</returns>
    public FilesSort Clicked(FilesSortColumn column) => new(column, column == Column && !Descending);
}
