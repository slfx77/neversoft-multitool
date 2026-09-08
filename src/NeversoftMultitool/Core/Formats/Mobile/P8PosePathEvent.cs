namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PosePathEvent(
    int Offset,
    int Kind,
    int StartMilliseconds,
    int DurationMilliseconds,
    string PayloadHex,
    string RawHex);
