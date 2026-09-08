namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PosePathStrip(
    int Index,
    IReadOnlyList<int> SectionOffsets,
    IReadOnlyList<P8PosePathSegment> Segments,
    IReadOnlyList<P8PosePathInterval> Intervals,
    IReadOnlyList<P8PosePathEvent> Events);
