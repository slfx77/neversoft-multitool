namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationAction(
    int Offset,
    int Length,
    string RawHex,
    int Index,
    int PackedKindFlags,
    int Kind,
    int Flags,
    IReadOnlyList<int> NativeBytes,
    IReadOnlyList<int> NativeShorts,
    IReadOnlyList<int> NativeIntegers,
    IReadOnlyList<int>? TargetWords);
