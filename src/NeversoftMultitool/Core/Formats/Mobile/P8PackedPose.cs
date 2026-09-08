namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PackedPose(
    int Index,
    int Offset,
    int EncodedLength,
    string Sha256,
    int AnglePaddingBits,
    int AnglePaddingCode,
    int RadialPaddingBits,
    int RadialPaddingCode,
    IReadOnlyList<P8PoseJointCodes> Joints);
