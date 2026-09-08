using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugSceneManifest(
    string Source,
    bool IsLevelPack,
    int Tick,
    string Timing,
    ThugSceneView View,
    ThugLevel Level,
    IReadOnlyList<ThugObjectType> ObjectTypes,
    IReadOnlyList<ThugObjectPose> Poses,
    IReadOnlyList<int> DrawOrder,
    IReadOnlyList<string> Limitations);
