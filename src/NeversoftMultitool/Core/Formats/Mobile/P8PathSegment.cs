namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PathSegment(
    int Offset,
    int ByteLength,
    int Shape,
    int Flags,
    int Repetitions,
    int StartDistance,
    int EndDistance,
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    int? ExtraAngle,
    int? ExtraOffset);
