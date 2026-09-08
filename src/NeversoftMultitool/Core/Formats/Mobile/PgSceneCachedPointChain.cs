namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneCachedPointChain(
    int Layer,
    int Definition,
    int SourceDefinitionOffset,
    int SourceScaleIndex,
    int ProjectionDivisor,
    PgSceneScreenPoint NativeBounds,
    byte[] Color,
    IReadOnlyList<PgSceneScreenPoint> ProjectedPoints,
    IReadOnlyList<PgSceneCachedSegment> Segments);
