namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSpriteFrame(
    int Index,
    int SourceX,
    int SourceY,
    int Width,
    int Height,
    int OffsetX,
    int OffsetY,
    int LogicalWidth,
    int LogicalHeight)
{
    public bool Empty => Width == 0 || Height == 0;
}
