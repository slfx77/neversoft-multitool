namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseProfile(
    string ClassSha256,
    int ResourceBase,
    int FrameBytes,
    int AngleBitWidth,
    string EvaluatorSha256,
    string TimingMotionControllerSha256);
