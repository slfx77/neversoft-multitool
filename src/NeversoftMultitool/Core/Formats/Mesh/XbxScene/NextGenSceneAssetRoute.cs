namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal sealed record NextGenSceneAssetRoute(
    XbxScene Scene,
    string DisplayFormat,
    bool IsExactThawXenSkin,
    bool IsExactLaterXenSkin,
    bool IsExactLaterPs3Skin)
{
    internal string? ProvingGroundPs3ParkName { get; init; }
    internal bool IsProvingGroundPs3Park => ProvingGroundPs3ParkName is not null;
    internal MeshChecksumTextureResolver? ProvingGroundPs3ParkTextures { get; init; }
    internal bool IsP8Ps3Park { get; init; }
    internal bool IsP8XenRigid { get; init; }
    internal MeshChecksumTextureResolver? P8Ps3ParkTextures { get; init; }
    internal AssetSource? ThawXenParkTextureBank { get; init; }
}
