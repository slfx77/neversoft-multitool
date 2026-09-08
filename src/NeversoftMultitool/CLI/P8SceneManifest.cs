using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8SceneManifest(
    string Source,
    string SourceSha256,
    int ResourceBase,
    int NativeWidth,
    int NativeHeight,
    int Projection,
    P8SceneBounds Bounds,
    P8SceneView View,
    IReadOnlyList<P8LayerScale> Scales,
    IReadOnlyList<bool> EnabledLayers,
    IReadOnlyList<P8ObjectType> ObjectTypes,
    IReadOnlyList<P8SceneImage> Images,
    P8Environment Environment,
    P8Level Level,
    IReadOnlyList<string> Limitations)
{
    public int CachedSlopeCellSize { get; init; }
    public IReadOnlyList<P8GeneratedSlopeImage> GeneratedSlopeImages { get; init; } = [];
}
