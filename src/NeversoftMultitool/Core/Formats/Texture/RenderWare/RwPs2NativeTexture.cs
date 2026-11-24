namespace NeversoftMultitool.Core.Formats.Texture.RenderWare;

/// <summary>Identifies unnormalized source component integers; this does not select TEXA or shader arithmetic.</summary>
internal enum RwPs2TextureComponentEncoding
{
    /// <summary>Four original eight-bit components, including the unexpanded GS alpha byte.</summary>
    Rgba8,
    /// <summary>Original five-bit RGB integers and the one-bit alpha selector, each stored in one byte.</summary>
    Rgb5A1
}

/// <summary>One authored level of a paletted PS2 world texture, before and after applying its shared CLUT.</summary>
internal sealed record RwPs2MipLevel(int Width, int Height, ReadOnlyMemory<byte> PackedIndices,
    ReadOnlyMemory<byte> Pixels);

/// <summary>Owns one decoded level-zero raster while retaining every serialized sampling/register declaration.</summary>
/// <param name="Name">Exact original texture name including suffix.</param>
/// <param name="MaskName">Exact original mask name.</param>
/// <param name="Width">Declared level-zero width.</param><param name="Height">Declared level-zero height.</param>
/// <param name="Depth">Original pixel index/component depth.</param>
/// <param name="RasterFormat">Original format and raster flags.</param>
/// <param name="RasterVersion">Original swizzle layout version.</param>
/// <param name="FilterAddressing">Complete RW sampler word.</param>
/// <param name="Tex0">Complete serialized GS TEX0 word.</param>
/// <param name="Tex1Low">Only the serialized lower32 bits; no TEX1 high word is invented.</param>
/// <param name="Miptbp1">Complete serialized first mip pointer word.</param>
/// <param name="Miptbp2">Complete serialized second mip pointer word.</param>
/// <param name="PaletteOffset">Original header word at24.</param>
/// <param name="HeaderWord56">Original header word at56, retained without inferred semantics.</param>
/// <param name="HeaderWord60">Original header word at60, retained without inferred semantics.</param>
/// <param name="ComponentEncoding">Exact integer component domain of Pixels.</param>
/// <param name="Pixels">Independently decoded four-byte pixels; no normalization, TEXA or all-zero-alpha repair.</param>
internal sealed record RwPs2NativeTexture(string Name, string MaskName, int Width, int Height, int Depth,
    ushort RasterFormat, ushort RasterVersion, uint FilterAddressing, ulong Tex0, uint Tex1Low,
    ulong Miptbp1, ulong Miptbp2, uint PaletteOffset, uint HeaderWord56, uint HeaderWord60,
    RwPs2TextureComponentEncoding ComponentEncoding, ReadOnlyMemory<byte> Pixels)
{
    /// <summary>For a streamed mip chain, all stored levels starting at zero. Level zero shares Pixels above.</summary>
    internal IReadOnlyList<RwPs2MipLevel> MipChain { get; init; } = [];
}
