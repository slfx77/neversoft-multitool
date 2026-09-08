namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneSourceProfile(
    string RevisionSha256,
    IReadOnlyList<string> OriginalPackageSha256s,
    PgSceneBindings Bindings,
    int ViewportWidth,
    int ViewportHeight,
    int Projection,
    bool CachePointChains,
    bool ReleaseUnrequestedImages,
    bool PreloadAllImages,
    PgSceneSourceMethod SelectedAreaLoader,
    PgSceneSourceMethod SceneRenderer,
    IReadOnlyList<PgSceneSourceClass> Classes);
