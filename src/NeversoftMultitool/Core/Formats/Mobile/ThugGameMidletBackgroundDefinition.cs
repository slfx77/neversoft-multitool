namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletBackgroundDefinition(
    int Index,
    int MetadataOffset,
    sbyte ImageIndex,
    sbyte Flags,
    short VerticalOrigin,
    sbyte DepthExtent,
    sbyte AuthoredE,
    sbyte AuthoredF,
    short SourceX,
    short SourceY,
    short TileWidth,
    short TileHeight);
