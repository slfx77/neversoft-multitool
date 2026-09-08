using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugGameMidletAnimationManifest(
    string Timing,
    ThugAnimationCanvas Canvas,
    ThugGameMidletAnimation Animation);
