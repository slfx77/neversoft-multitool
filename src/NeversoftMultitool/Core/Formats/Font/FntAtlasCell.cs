namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>Where one glyph sits in a packed <see cref="FntAtlas" />.</summary>
public sealed record FntAtlasCell(int GlyphIndex, int X, int Y, int Width, int Height);
