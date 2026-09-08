namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8EvaluatedPose(
    int ClipId,
    int ClipOffset,
    int RequestedPhase,
    int Phase,
    int FirstKeyIndex,
    int NextKeyIndex,
    int Fraction256,
    bool Mirror,
    IReadOnlyList<P8JointPosition> PositionsQ8);
