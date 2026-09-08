namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationArea(
    int Offset,
    int Length,
    string RawHex,
    int Index,
    int NodeStart,
    int NodeCount,
    int Scene,
    IReadOnlyList<int> NativeIntegers);
