namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationGraphData(
    IReadOnlyList<int> ClipIds,
    IReadOnlyList<PgAnimationMotionKey> MotionKeys,
    IReadOnlyList<PgAnimationAction> Actions,
    IReadOnlyList<int> EdgeTargets,
    IReadOnlyList<PgAnimationNode> Nodes,
    IReadOnlyList<PgAnimationArea> Areas,
    IReadOnlyList<PgAnimationRoute> Routes);
