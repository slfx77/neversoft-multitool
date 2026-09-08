namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PosePathInterval(
    int Offset,
    int Flags,
    int StartMilliseconds,
    int DurationMilliseconds,
    string RawHex);
