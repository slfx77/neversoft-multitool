namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugLevelObject(
    int Index,
    int FileOffset,
    byte Type,
    byte RawFlags,
    byte SpawnFlags,
    short X,
    short RawY,
    short Depth,
    int AdjustedY,
    sbyte ParameterA,
    sbyte ParameterB,
    sbyte ParameterC,
    int AnimationIndex,
    int ScreenX,
    int ScreenY)
{
    public bool InitiallyVisible => (SpawnFlags & 3) == 0;
}
