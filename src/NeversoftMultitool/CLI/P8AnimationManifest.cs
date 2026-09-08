using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8AnimationManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    P8PoseProfile PoseProfile,
    P8PoseAssemblyProfile AssemblyProfile,
    IReadOnlyList<P8AssemblyResource> Resources,
    string PhaseCallerSha256,
    string PlacementSha256,
    P8AnimationTimeline Timeline,
    P8PoseData PoseData,
    P8BodyData Body,
    IReadOnlyList<P8AnimationFrame> Frames,
    IReadOnlyList<string> Limitations);
