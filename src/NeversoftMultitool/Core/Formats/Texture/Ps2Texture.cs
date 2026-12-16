namespace NeversoftMultitool.Core.Formats.Texture;

public sealed record Ps2Texture(
    uint Checksum,
    int Width,
    int Height,
    uint Psm,
    uint Cpsm,
    byte[]? Pixels,
    string? Name = null)
{
    /// <summary>
    ///     Whether every texel was fully transparent in the game's file. <see cref="Pixels" /> is then opaque, so that the picture
    ///     can be seen. A surface that tests for transparency shows nothing of it.
    /// </summary>
    internal bool IsTransparent { get; init; }
}
