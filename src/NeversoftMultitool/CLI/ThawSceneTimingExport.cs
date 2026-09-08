using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThawSceneTimingExport(
    int Milliseconds,
    IReadOnlyDictionary<string, string> CallerSha256,
    IReadOnlyList<ThawSceneClock> Clocks,
    IReadOnlyList<ThawAnimationTable> Tables,
    IReadOnlyList<ThawSceneClockSample> Samples);
