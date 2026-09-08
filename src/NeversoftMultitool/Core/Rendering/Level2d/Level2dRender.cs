namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>One rendered 2D level image: row-major RGBA, 4 bytes per pixel.</summary>
/// <remarks>
///     Wraps the producer's buffer rather than copying it — a level's art runs to
///     millions of pixels (the THPS2 GBA Hangar alone is 2064x1344).
/// </remarks>
public readonly record struct Level2dRender(int Width, int Height, byte[] Rgba);
