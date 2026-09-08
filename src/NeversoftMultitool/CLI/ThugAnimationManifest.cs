using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugAnimationManifest(
    string Timing,
    int? InitialSprite,
    byte InitialFlags,
    ThugAnimationCanvas Canvas,
    ThugAnimation Animation);
