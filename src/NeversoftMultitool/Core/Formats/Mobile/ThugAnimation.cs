namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugAnimation(
    int Index,
    IReadOnlyList<ThugAnimationFrame> Frames,
    string EndReason,
    int? CycleStartFrame,
    int CycleDeltaX,
    int CycleDeltaY);
