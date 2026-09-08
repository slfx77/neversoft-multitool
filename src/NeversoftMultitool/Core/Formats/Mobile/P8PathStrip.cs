namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PathStrip(
    int Index,
    IReadOnlyList<int> SectionOffsets,
    IReadOnlyList<P8PathSegment> Segments,
    IReadOnlyList<P8PathInterval> Intervals,
    IReadOnlyList<P8PathEvent> Events);
