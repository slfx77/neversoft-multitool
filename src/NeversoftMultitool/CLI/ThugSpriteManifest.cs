using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugSpriteManifest(
    string Source,
    IReadOnlyList<ThugSprite> Sprites,
    IReadOnlyList<int> AnimationOffsets,
    string Notes);
