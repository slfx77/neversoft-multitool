namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneFrameSample(
    int Order,
    ThawGraphNodeBinding Action,
    ThawGraphNodeBinding Target,
    ThawAnimationSample Sample,
    ThawSpriteFrame Frame);
