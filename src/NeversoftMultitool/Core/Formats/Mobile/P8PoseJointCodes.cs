namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseJointCodes(
    int Joint,
    int? AngleCode,
    int? AngleDegrees,
    int? RadialCode,
    int? RadialNormalized256);
