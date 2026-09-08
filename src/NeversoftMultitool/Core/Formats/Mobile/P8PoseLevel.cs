namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseLevel(
    int Index,
    int ResourceId,
    int DurationMilliseconds,
    int Environment,
    IReadOnlyList<P8PosePathStrip> Strips);
