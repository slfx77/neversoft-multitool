namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationSourceProfile(
    string SourceRevisionSha256,
    int ResourceId,
    int SceneCount,
    PgSceneSourceMethod Loader,
    IReadOnlyDictionary<string, PgSceneSourceMethod> Methods);
