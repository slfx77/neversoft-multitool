namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8DecorationPattern(
    int TypeId,
    int Offset,
    int PeriodFraction,
    IReadOnlyList<P8DecorationPart> Parts);
