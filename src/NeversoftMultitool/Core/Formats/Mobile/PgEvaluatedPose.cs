namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgEvaluatedPose(
    int ClipId,
    int ClipOffset,
    int RequestedPhase,
    int Phase,
    int FirstKeyIndex,
    int NextKeyIndex,
    bool Wrap,
    int Fraction256,
    int OrderKey,
    int OrderIndex,
    bool Mirror,
    IReadOnlyList<int> Components,
    IReadOnlyList<PgJointPosition> PositionsQ8,
    IReadOnlyList<PgJointDecision> Decisions);
