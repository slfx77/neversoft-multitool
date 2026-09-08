namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationRoute(
    int Offset,
    int Length,
    string RawHex,
    int Index,
    int AreaStart,
    int RetainedSecondWord);
