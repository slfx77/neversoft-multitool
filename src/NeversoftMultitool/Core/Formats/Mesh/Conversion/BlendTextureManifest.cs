namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendTextureManifest
{
    public required string Name { get; init; }
    public string? PngPath { get; init; }
    public string? RgbaPath { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public required string WrapU { get; init; }
    public required string WrapV { get; init; }
    public uint? NativeChecksum { get; init; }
    /// <summary>Portable sampler preference; native material recipes may use their own filter state.</summary>
    public bool? NearestFilter { get; init; }
    /// <summary>Authored PSP levels, including a reference to the existing base image at level zero.</summary>
    public List<BlendTextureMipManifest>? NativePspMipLevels { get; init; }
}

internal sealed class BlendTextureMipManifest
{
    public required int Level { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string RgbaPath { get; init; }
}
