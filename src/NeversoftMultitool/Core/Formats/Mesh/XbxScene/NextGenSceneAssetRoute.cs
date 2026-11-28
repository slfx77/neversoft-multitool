namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal sealed record NextGenSceneAssetRoute(
    XbxScene Scene,
    string DisplayFormat,
    bool IsExactThawXenSkin,
    bool IsExactLaterXenSkin,
    bool IsExactLaterPs3Skin)
{
    internal AssetSource? ThawXenParkTextureBank { get; init; }
}
