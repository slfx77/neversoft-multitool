namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains one original RenderWare texture filter/addressing word without supplying missing sampler defaults.</summary>
/// <param name="RawWord">The little-endian word from an exactly four-byte texture struct.</param>
public sealed record RwTextureSampler(uint RawWord)
{
    /// <summary>Gets the source filter value: nearest/linear are 1/2 and mip-filter combinations are 3 through 6.</summary>
    public byte FilterMode => (byte)(RawWord & 0xFF);

    /// <summary>Gets horizontal addressing: repeat, mirror, clamp and border are 1 through 4; zero is unresolved.</summary>
    public byte AddressU => (byte)((RawWord >> 8) & 0xF);

    /// <summary>Gets vertical addressing after applying RenderWare's explicit zero-inherits-horizontal rule.</summary>
    public byte AddressV => (RawWord & 0xF000) == 0 ? AddressU : (byte)((RawWord >> 12) & 0xF);

    /// <summary>Gets whether a mip filter requests generated rather than authored lower levels.</summary>
    public bool RequestsGeneratedMipmaps => FilterMode is >= 3 and <= 6 && (RawWord & 0x10000) == 0;
}
