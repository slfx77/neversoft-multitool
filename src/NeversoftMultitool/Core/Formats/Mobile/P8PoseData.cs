namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseData(
    int ResourceBase,
    int AngleBitWidth,
    int FrameBytes,
    IReadOnlyList<P8PoseResource> Resources,
    IReadOnlyList<P8PoseJoint> JointDefinitions,
    IReadOnlyList<P8PackedPose> Poses,
    IReadOnlyList<P8PoseClipReference> ClipReferences,
    IReadOnlyList<P8PoseClip> Clips,
    IReadOnlyList<P8PoseLevel> Levels);
