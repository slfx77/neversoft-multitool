namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>
///     One glyph of a Neversoft bitmap font, in source table order.
/// </summary>
/// <remarks>
///     <see cref="Pixels" /> holds one value per pixel in row-major order. For
///     <see cref="FntLayout.PalettedWithAdvance" /> those are CLUT indices; for
///     <see cref="FntLayout.CompactWithoutPalette" /> no CLUT ships, so what they denote is
///     unproven and the exporter renders them as coverage.
/// </remarks>
public sealed record FntGlyph
{
    /// <summary>Zero-based position in the file's glyph table.</summary>
    public required int Index { get; init; }

    /// <summary>Glyph bitmap width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Glyph bitmap height in rows.</summary>
    public required int Height { get; init; }

    /// <summary>
    ///     Rows above the text baseline. Signed: the corpus contains -1 and -2, which
    ///     place the whole glyph below the baseline.
    /// </summary>
    public required int Baseline { get; init; }

    /// <summary>
    ///     Pen advance in pixels. Absent from <see cref="FntLayout.CompactWithoutPalette" />
    ///     files, where it is reported as <see langword="null" /> rather than invented.
    /// </summary>
    public required int? AdvanceWidth { get; init; }

    /// <summary>Raw stored width, in four-pixel units for legacy layouts and pixels for indexed atlases.</summary>
    public required int WidthUnits { get; init; }

    /// <summary>Absolute byte offset of this glyph's pixels within the source file.</summary>
    public required int PixelDataOffset { get; init; }

    /// <summary>
    ///     Glyph pixel byte count, including any legacy glyph padding. Indexed atlas rows
    ///     are strided by the source atlas width.
    /// </summary>
    public required int PixelDataLength { get; init; }

    /// <summary>One unpacked value per pixel in row-major order.</summary>
    public required byte[] Pixels { get; init; }

    /// <summary>Authored signed character code, preserved for special slots and duplicates.</summary>
    public int? SourceCode { get; init; }

    /// <summary>Source atlas column of the glyph rectangle.</summary>
    public int? SourceX { get; init; }

    /// <summary>Source atlas row of the glyph rectangle.</summary>
    public int? SourceY { get; init; }
}
