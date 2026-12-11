using NeversoftMultitool.Core.Formats.Mesh.Conversion;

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
    internal string? ProvingGroundPs3PropName { get; init; }
    internal bool IsProvingGroundPs3Prop => ProvingGroundPs3PropName is not null;
    internal MeshChecksumTextureResolver? ProvingGroundPs3BaseTextures { get; init; }
    internal string? ProvingGroundXenParkName { get; init; }
    internal bool IsProvingGroundXenPark => ProvingGroundXenParkName is not null;
    internal bool IsProvingGroundXenBell { get; init; }
    internal string? ProvingGroundXenPropName { get; init; }
    internal bool IsProvingGroundXenProp => ProvingGroundXenPropName is not null;
    internal MeshChecksumTextureResolver? ProvingGroundXenBaseTextures { get; init; }
    internal string? P8Ps3ParkName { get; init; }
    internal P8Ps3TrainingScene? TrainingScene { get; init; }
    internal bool IsP8Ps3Park => P8Ps3ParkName is not null;
    internal bool IsP8XenRigid { get; init; }
    internal MeshChecksumTextureResolver? P8Ps3ParkTextures { get; init; }
    internal AssetSource? ThawXenParkTextureBank { get; init; }
}
