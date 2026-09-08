namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneClockSample(
    int MemberIndex,
    ThawGraphNodeBinding? Clock,
    int RequestedMilliseconds,
    int? ClockMilliseconds,
    IReadOnlyList<ThawSceneFrameSample> Actions);
