// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     One record of the main-menu table in a Spider-Man shell.bin: a menu choice and the model the menu shows while
///     the choice is highlighted.
/// </summary>
/// <remarks>
///     A record is ten 32-bit words (<see cref="PsxSpiderManShellTables" />). The menu's record setup (shell+0x80A0 in
///     the 2000-9-1 final) passes the file name at +16 to the region lookup (EXE 0x8005904C), copies the model at +20
///     to the item's model, the angles at +24 and +28 to its X and Z angles, and the words at +32 and +36, shifted
///     left by 12, to its Y and Z position; the id at +12 is the value the menu returns (shell+0x8C50-0x8C60). One item
///     is created and set again from the highlighted record on every pass (shell+0x83AC-0x83C8, shell+0x8AE8), so the
///     menu shows one record's model at a time. The words at +0 and +4 are not exposed: their use was not traced.
/// </remarks>
/// <param name="Index">The record's place in the table, from 0.</param>
/// <param name="Label">The choice's label (+8), such as <c>memory</c>.</param>
/// <param name="Id">The value the menu returns for the choice (+12).</param>
/// <param name="File">The name of the model file the menu shows (+16), without extension, such as <c>icons</c>.</param>
/// <param name="Model">The index in that file's model table of the model the menu shows (+20).</param>
/// <param name="AngleX">The item's X angle (+24), in 4096ths of a turn.</param>
/// <param name="AngleZ">The item's Z angle (+28), in 4096ths of a turn.</param>
/// <param name="PositionY">The item's Y position (+32) before the shift by 12.</param>
/// <param name="PositionZ">The item's Z position (+36) before the shift by 12.</param>
internal sealed record PsxSpiderManMenuRecord(
    int Index,
    string Label,
    int Id,
    string File,
    int Model,
    int AngleX,
    int AngleZ,
    int PositionY,
    int PositionZ);
