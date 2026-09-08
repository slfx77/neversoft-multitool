namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletObjectInstance(
    int Index,
    int MetadataOffset,
    sbyte DefinitionIndex,
    short X,
    short Elevation,
    short Depth,
    short StateBits,
    sbyte Layer,
    short ExtentX,
    short ExtentY,
    short ExtentDepth,
    short AuthoredJ,
    short AuthoredK);
