using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgAnimationManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    PgAnimationCommand.Options Selection,
    PgAnimationSourceProfile AnimationProfile,
    PgBodySourceProfile BodyProfile,
    PgBodyResource GraphResource,
    PgBodyData Body,
    PgAnimationGraphData Graph,
    PgAnimationTimeline Timeline,
    IReadOnlyList<PgAnimationFrame> Frames,
    IReadOnlyList<string> Limitations);
