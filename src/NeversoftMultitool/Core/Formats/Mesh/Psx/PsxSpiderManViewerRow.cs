// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     One row of the character-viewer table in a Spider-Man shell.bin: a figure the viewer shows, the model file it
///     loads and the clip lists it plays from.
/// </summary>
/// <remarks>
///     A row is seventeen 32-bit words (<see cref="PsxSpiderManShellTables" />). The viewer (shell+0xBE90-0xBEE4 in
///     the 2000-9-1 final) passes the model name (+4), the type (+8), 4096 and the words from +32 to +64 to the
///     figure's constructor (shell+0x51B8); the name at +0 is not passed. The constructor stores the type as the
///     item's 16-bit type (+0x34, shell+0x52B0) and the five list pointers at +40 to +56 in the figure
///     (item+0x1A0 to +0x1B0). The clip chooser (shell+0x5C54) picks at random one of the first three lists that is
///     not null and plays clips from it, read as 16-bit values up to 0xFFFF (shell+0x5D40-0x5D64). The other words
///     are not exposed: the word at +36 is kept apart from the lists (item+0x1BC) and is played only when the first
///     three lists are all null (shell+0x5CA4 and shell+0x5E34), which no row does.
/// </remarks>
/// <param name="Index">The row's place in the table, from 0.</param>
/// <param name="Name">The name the viewer shows (+0), such as <c>Henchman</c>.</param>
/// <param name="Model">The name of the model file the viewer loads (+4), without extension, such as <c>henchman</c>.</param>
/// <param name="Type">The figure type (+8), such as 312 for the henchman.</param>
/// <param name="OpeningLists">
///     The five clip lists at +40 to +56 in order. An entry is null where the pointer is null, else the clip numbers
///     before the 0xFFFF that ends the list (which may be none).
/// </param>
internal sealed record PsxSpiderManViewerRow(
    int Index,
    string Name,
    string Model,
    int Type,
    IReadOnlyList<IReadOnlyList<int>?> OpeningLists);
