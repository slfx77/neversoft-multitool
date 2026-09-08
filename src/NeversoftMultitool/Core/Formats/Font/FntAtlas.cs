namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>A packed RGBA sheet holding every glyph of one font.</summary>
public sealed record FntAtlas(byte[] Rgba, int Width, int Height, int Padding, FntAtlasCell[] Cells);
