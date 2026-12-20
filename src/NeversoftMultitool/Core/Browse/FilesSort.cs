// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Tables;

namespace NeversoftMultitool.Core.Browse;

/// <summary>A column the Files table sorts by.</summary>
internal enum FilesSortColumn
{
    /// <summary>No column: rows stay in listing order (folders first, then natural name order).</summary>
    None,

    /// <summary>The Name column, in natural order without case.</summary>
    Name,

    /// <summary>The type shown in Details, in the window's language.</summary>
    Type,

    /// <summary>The Size column, by bytes; a level or an unknown length sorts first.</summary>
    Size,

    /// <summary>The Folder command, by the row's folder below the level.</summary>
    Folder
}

/// <summary>The Files table's sort: one column and a direction.</summary>
/// <param name="Column">The sorted column, or None for the listing order.</param>
/// <param name="Descending">Whether the column's order is reversed; rows that compare equal keep listing order.</param>
internal readonly record struct FilesSort(FilesSortColumn Column, bool Descending)
{
    /// <summary>Maps the shared table and toolbar to the existing node sort, keeping folder order available separately.</summary>
    /// <param name="sort">The active header or menu selection.</param>
    /// <returns>The sort to apply to the listing on the worker.</returns>
    internal static FilesSort FromTable(TableSort sort) => sort.ColumnId switch
    {
        "name" => new(FilesSortColumn.Name, !sort.Ascending),
        "details" => new(FilesSortColumn.Type, !sort.Ascending),
        "size" => new(FilesSortColumn.Size, !sort.Ascending),
        "folder" => new(FilesSortColumn.Folder, !sort.Ascending),
        _ => default
    };
}
