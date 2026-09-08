namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     One entry of the cartridge's gap table: a named trick gap, or the
///     category header that introduces a run of them.
/// </summary>
/// <param name="Offset">Where the record sits in the ROM.</param>
/// <param name="Flags">The record's leading word. Read, not decoded.</param>
/// <param name="Id">
///     The gap id the level's entity records carry, or
///     <see cref="GbaGapTable.CategoryId" /> for a category header.
/// </param>
/// <param name="Score">The gap's score. Meaningless on a category header.</param>
/// <param name="Name">The gap's name exactly as the ROM spells it.</param>
public readonly record struct GbaGap(int Offset, uint Flags, int Id, int Score, string Name)
{
    public bool IsCategory => Id == GbaGapTable.CategoryId;
}
