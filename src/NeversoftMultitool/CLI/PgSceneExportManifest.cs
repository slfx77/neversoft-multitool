using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgSceneExportManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    bool KnownOriginalPackage,
    PgSceneSourceProfile Profile,
    IReadOnlyList<PgSceneSourceResource> ResourceRoutes,
    PgSceneData Data,
    IReadOnlyList<PgSceneExportImage> Images,
    IReadOnlyList<int> SelectedAreas,
    IReadOnlyList<PgSceneExportView> Views,
    IReadOnlyList<string> Limitations)
{
    public IReadOnlyList<PgSceneCachedPointChain> PointChainCaches { get; init; } = [];
}
