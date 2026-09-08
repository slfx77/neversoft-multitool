using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgPoseRenderManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    PgBodySourceProfile BodyProfile,
    IReadOnlyList<PgBodyResource> Resources,
    IReadOnlyList<PgBodyJoint> Joints,
    PgBodyPose FirstPose,
    PgBodyPose NextPose,
    PgBodyClip Clip,
    IReadOnlyList<PgBodyComponent> Components,
    IReadOnlyList<PgBodyAtlas> Atlases,
    PgPoseRenderPlan Render,
    string RgbaSha256,
    IReadOnlyList<string> Limitations);
