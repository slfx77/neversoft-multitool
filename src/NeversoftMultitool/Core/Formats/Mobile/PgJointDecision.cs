namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgJointDecision(
    int Joint,
    int Selector,
    int SourceAngle,
    int TargetAngle,
    int SourceRadius256,
    int TargetRadius256,
    int Fraction256,
    int OffsetXQ8,
    int OffsetYQ8);
