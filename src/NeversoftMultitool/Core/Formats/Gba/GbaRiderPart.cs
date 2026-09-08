namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>One part of a rider's texture page: where it goes, and what it is.</summary>
/// <param name="PartId">The part's index, which is also its row in the layout table.</param>
/// <param name="X">Left edge in the 64x64 page.</param>
/// <param name="Y">Top edge in the 64x64 page.</param>
/// <param name="Width">Width in texels.</param>
/// <param name="Height">Height in texels.</param>
/// <param name="PaletteBase">The palette index the part's local colour 0 lands on.</param>
/// <param name="Colours">The part's own palette, as BGR555 words.</param>
/// <param name="Pixels">The decompressed local indices, row-major at <paramref name="Width" />.</param>
public readonly record struct GbaRiderPart(
    int PartId,
    int X,
    int Y,
    int Width,
    int Height,
    int PaletteBase,
    IReadOnlyList<ushort> Colours,
    byte[] Pixels);
