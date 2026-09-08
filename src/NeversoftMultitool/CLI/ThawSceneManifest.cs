using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

internal sealed record ThawSceneManifest(
    string Source,
    string JoinedSha256,
    string Profile,
    string LoaderSha256,
    int LanguageCode,
    IReadOnlyList<int?> ResourceKeys,
    IReadOnlyList<ThawSceneOriginal> Originals,
    IReadOnlyList<ThawSceneSpriteExport> SpriteBanks,
    IReadOnlyList<ThawSceneExport> Scenes,
    string Limitations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ThawSceneTimingExport? Timing = null);
