namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendTextureMipManifest
{
    public required int Level { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string RgbaPath { get; init; }
}
