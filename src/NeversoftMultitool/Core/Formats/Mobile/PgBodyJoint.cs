namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyJoint(
    int Index,
    int Parent,
    int Mirror,
    int Maximum,
    int? ExplicitIndex,
    int? RadialOffset,
    int RadialBits);
