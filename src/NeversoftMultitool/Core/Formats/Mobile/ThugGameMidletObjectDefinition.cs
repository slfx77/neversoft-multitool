namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletObjectDefinition(
    int Index,
    int MetadataOffset,
    sbyte ImageIndex,
    short SourceX,
    short SourceY,
    short ClipWidth,
    short ClipHeight,
    short ExtentX,
    short ExtentY,
    short ExtentDepth,
    int Flags);
