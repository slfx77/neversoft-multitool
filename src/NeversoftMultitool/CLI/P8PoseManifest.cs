using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8PoseManifest(
    string Source,
    string SourceSha256,
    P8PoseProfile Profile,
    P8PoseData Data,
    IReadOnlyList<string> Limitations);
