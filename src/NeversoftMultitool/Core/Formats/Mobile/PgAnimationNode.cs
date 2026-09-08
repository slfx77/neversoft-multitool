namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationNode(
    int Offset,
    int Length,
    string RawHex,
    int Index,
    int PackedLinksMirror,
    IReadOnlyList<int> NativeShorts,
    int LinkStart,
    int LinkCount,
    int Action,
    int X,
    int Y,
    int MirrorCode);
