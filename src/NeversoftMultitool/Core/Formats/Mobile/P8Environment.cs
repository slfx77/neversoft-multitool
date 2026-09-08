namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8Environment(
    int Id,
    int UpperColor,
    int LowerColor,
    int DisplayLayer,
    int SourceLayer,
    IReadOnlyList<P8DecorationPattern> Patterns);
