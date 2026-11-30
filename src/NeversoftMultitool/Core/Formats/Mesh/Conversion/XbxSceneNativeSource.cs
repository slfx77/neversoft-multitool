namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record XbxSceneNativeSource(
    XbxScene.XbxScene Scene,
    MeshChecksumTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.XbxScene)
{
    internal bool IsProvingGroundPs3Park { get; init; }
    internal bool IsP8Ps3Park { get; init; }
    internal bool IsThawXenPark { get; init; }
}
