namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletBackgroundSegment(
    int Index,
    int MetadataOffset,
    sbyte Layer,
    sbyte DefinitionIndex,
    short RepeatOrGapLength,
    short Elevation,
    short Depth,
    int CumulativeStartX,
    int CumulativeEndXExclusive)
{
    public bool IsGap => DefinitionIndex < 0;
    public int NativeEndX => unchecked(CumulativeEndXExclusive - 1);
}
