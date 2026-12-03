namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendMaterialManifest
{
    public BlendP8XenVertexColor? P8XenVertexColor { get; set; }
    public BlendP8Ps3TerrainLighting? P8Ps3TerrainLighting { get; set; }
    public BlendP8Ps3Wibbler? P8Ps3Wibbler { get; set; }
    public BlendP8Ps3Water? P8Ps3Water { get; set; }
    public BlendProvingGroundWater? ProvingGroundWater { get; set; }
    public BlendProvingGroundSkinLayers? ProvingGroundSkinLayers { get; set; }
    public BlendRwBspSourceColor? RwBspSourceColor { get; set; }
    public required string Name { get; init; }
    public required float[] BaseColor { get; init; }
    public int? TextureIndex { get; init; }
    public required string AlphaMode { get; init; }
    public float AlphaCutoff { get; init; }
    public bool DoubleSided { get; init; }
    public bool Unlit { get; init; }
    public required List<Dictionary<string, object?>> NativeMetadata { get; init; }
}
