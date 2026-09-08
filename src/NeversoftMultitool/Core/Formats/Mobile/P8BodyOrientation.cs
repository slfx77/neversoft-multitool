namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8BodyOrientation(
    int Index,
    int ClockwiseDegrees,
    int Width,
    int Height,
    int OffsetX,
    int OffsetY,
    int LogicalWidth,
    int LogicalHeight);
