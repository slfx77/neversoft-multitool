using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8PoseRenderManifest(
    string Source,
    string SourceSha256,
    P8PoseProfile PoseProfile,
    P8PoseAssemblyProfile AssemblyProfile,
    IReadOnlyList<P8AssemblyResource> Resources,
    IReadOnlyList<P8PoseJoint> JointDefinitions,
    P8PackedPose FirstPose,
    P8PackedPose NextPose,
    P8PoseClip Clip,
    P8BodyData Body,
    P8PoseRenderPlan Render,
    string RgbaSha256,
    IReadOnlyList<string> Limitations);
