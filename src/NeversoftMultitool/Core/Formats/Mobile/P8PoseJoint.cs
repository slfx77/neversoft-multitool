namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseJoint(
    int Index,
    int HierarchyOffset,
    int Parent,
    int Mirror,
    int LengthOffset,
    int MaximumLength,
    int? AngleBitOffset,
    int AngleBitWidth,
    int? RadialBitOffset,
    int RadialBitWidth);
