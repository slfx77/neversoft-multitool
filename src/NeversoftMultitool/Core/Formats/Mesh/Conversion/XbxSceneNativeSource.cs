using System.Numerics;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record XbxSceneNativeSource(
    XbxScene.XbxScene Scene,
    MeshChecksumTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.XbxScene)
{
    internal bool IsProvingGroundPs3Park { get; init; }
    internal bool IsProvingGroundPs3Prop { get; init; }
    internal bool IsProvingGroundXenPark { get; init; }
    internal bool IsProvingGroundXenBell { get; init; }
    internal bool IsProvingGroundXenProp { get; init; }
    internal ProvingGroundWarehousePlacements? WarehousePlacements { get; init; }
    internal bool IsP8Ps3Park { get; init; }
    internal P8Ps3ParkTextureBank? P8Ps3ParkTextures { get; init; }
    internal CameraFrame? OpeningParkCamera { get; init; }
    internal IReadOnlyList<ModelVisibilityGroup>? AppliedTrainingVisibility { get; init; }
    internal IReadOnlyDictionary<uint, Matrix4x4?>? TrainingCollisionOverrides { get; init; }
    internal bool IsP8XenRigid { get; init; }
    internal bool IsP8XenPark { get; init; }
    internal bool IsThawXenPark { get; init; }
    internal bool IsConsoleHavokPark => IsP8Ps3Park || IsP8XenPark || IsProvingGroundPs3Park || IsProvingGroundXenPark;
}
