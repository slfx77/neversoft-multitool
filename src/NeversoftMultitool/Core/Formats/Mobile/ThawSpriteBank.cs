namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSpriteBank(
    ThawGraphNodeBinding Binding,
    ThawGraphNodeBinding Table,
    ThawGraphNodeBinding Image,
    IReadOnlyList<ThawSpriteFrame> Frames);
