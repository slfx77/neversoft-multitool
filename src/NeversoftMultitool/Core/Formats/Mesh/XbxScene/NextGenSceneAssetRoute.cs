namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal sealed record NextGenSceneAssetRoute(
    XbxScene Scene,
    string DisplayFormat,
    bool IsExactThawXenSkin,
    bool IsExactLaterXenSkin,
    bool IsExactLaterPs3Skin)
{
    internal bool IsP8Ps3Park { get; init; }
    internal MeshChecksumTextureResolver? P8Ps3ParkTextures { get; init; }
    internal AssetSource? ThawXenParkTextureBank { get; init; }
}
