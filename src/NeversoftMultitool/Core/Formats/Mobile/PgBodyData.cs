namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyData(
    string Package,
    int ResourceBase,
    IReadOnlyList<PgBodyResource> Resources,
    IReadOnlyList<PgBodyJoint> Joints,
    int AngleBits,
    int FrameBytes,
    int RadialBits,
    IReadOnlyList<PgBodyPose> Poses,
    IReadOnlyList<int> ClipOffsets,
    IReadOnlyList<PgBodyClip> Clips,
    IReadOnlyList<PgBodyComponent> Components,
    IReadOnlyList<PgBodyGroup> Groups,
    IReadOnlyList<PgBodyAtlas> Atlases,
    IReadOnlyList<PgBodyOrder> Orders,
    IReadOnlyList<PgBodyOrderTransitions> OrderTransitions);
