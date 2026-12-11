namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendWiiFourLayerCoordinates(string Uv2Buffer, string Uv3Buffer);

internal sealed class BlendPrimitiveManifest
{
    public required string Name { get; init; }
    public int MaterialIndex { get; init; }
    public required string VertexBuffer { get; init; }
    public int VertexCount { get; init; }
    public string? SecondaryTexCoordBuffer { get; init; }
    public BlendWiiFourLayerCoordinates? WiiFourLayerCoordinates { get; init; }
    public string? WiiGxNormalBasisBuffer { get; init; }
    public BlendP8Ps3TerrainCoordinates? P8Ps3TerrainCoordinates { get; init; }
    public BlendP8Ps3WibblerCoordinates? P8Ps3WibblerCoordinates { get; init; }
    public List<BlendPs3SkinAttributeBuffer>? ProvingGroundSkinAttributes { get; init; }
    public required string IndexBuffer { get; init; }
    public int IndexCount { get; init; }
    public int TriangleCount { get; init; }
    public BlendSkinManifest? Skin { get; init; }
    public string? TextureWibbleBuffer { get; init; }
    public string? NdsNormalBuffer { get; init; }
    public string? NdsNormalJointsBuffer { get; init; }
    public string? ColourPulseBuffer { get; init; }
    public List<BlendMorphTargetManifest>? MorphTargets { get; init; }
    public required List<Dictionary<string, object?>> NativeMetadata { get; init; }
}
