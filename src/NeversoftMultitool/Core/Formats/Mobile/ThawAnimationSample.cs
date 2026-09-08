namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawAnimationSample(
    int RequestedMilliseconds,
    int PeriodMillisecondsPosition,
    int KeyIndex,
    int NextKeyIndex,
    IReadOnlyList<int> Values,
    IReadOnlyList<int> FixedPointValues);
