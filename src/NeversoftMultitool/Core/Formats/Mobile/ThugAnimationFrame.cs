namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugAnimationFrame(
    int Tick,
    int CommandOffset,
    int ActiveAnimation,
    int? SpriteIndex,
    int X,
    int Y,
    byte Flags,
    byte EventFlags,
    bool KeepsPreviousSprite)
{
    public bool FlipHorizontal => (Flags & 4) != 0;
}
