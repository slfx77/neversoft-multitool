namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneClock(
    int MemberIndex,
    ThawGraphNodeBinding Root,
    ThawGraphNodeBinding? Clock,
    int? InitialMilliseconds,
    int? RawPaused,
    int? SpeedFixedPoint,
    IReadOnlyList<ThawSceneFrameAction> Actions);
