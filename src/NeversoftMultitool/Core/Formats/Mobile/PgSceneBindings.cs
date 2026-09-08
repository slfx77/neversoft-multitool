namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneBindings(
    int MatrixResource,
    int ImageBanksResource,
    int ImageOffsetsResource,
    int VisibilityResource,
    IReadOnlyList<PgCollectibleBinding> Collectibles);
