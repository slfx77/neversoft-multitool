namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>Dimensions, font metrics, and embedded RGBA palette of a version-1 font atlas.</summary>
public sealed record FntIndexedAtlas(int Width, int Height, int DefaultHeight, int DefaultBaseline, byte[] Palette);
