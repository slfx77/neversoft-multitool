namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugLevel(
    int Index,
    int MapFileOffset,
    int ObjectFileOffset,
    int ModuleWidth,
    int ModuleHeight,
    int[] ModuleIds,
    ThugTileSet TileSet,
    ThugImage? Backdrop,
    IReadOnlyList<ThugLevelObject> Objects)
{
    public int PixelWidth => ModuleWidth * 32;
    public int PixelHeight => ModuleHeight * 16;
}
