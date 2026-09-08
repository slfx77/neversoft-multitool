using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugGameMidletSpriteManifest(
    string Source,
    IReadOnlyList<ThugGameMidletSprite> Sprites,
    IReadOnlyList<short> SequenceWords,
    string Timing,
    string Limitations);
