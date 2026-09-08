namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseAssemblyProfile(
    string ClassSha256,
    int ResourceBase,
    int ViewportWidth,
    int ViewportHeight,
    int ProjectionNumerator,
    string CenterSource,
    string CacheMode,
    string ComponentDrawSha256,
    string FrontSelectionSha256,
    string CacheBuilderSha256,
    string CacheDrawSha256,
    string SinSha256,
    string CosSha256);
