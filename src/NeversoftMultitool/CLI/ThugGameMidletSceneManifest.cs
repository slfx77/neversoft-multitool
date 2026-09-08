using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugGameMidletSceneManifest(
    string Source,
    string SourceSha256,
    ThugGameMidletSceneFile Scene,
    IReadOnlyDictionary<int, string> ImageFiles,
    string MetadataFile,
    string AdjacencyFile,
    string? ViewImageFile,
    string? ViewManifestFile,
    string Coordinates,
    string Limitations);
