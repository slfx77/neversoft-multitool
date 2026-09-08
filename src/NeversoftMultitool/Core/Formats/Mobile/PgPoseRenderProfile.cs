namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgPoseRenderProfile(
    string SourceRevisionSha256,
    int NativeWidth,
    int NativeHeight,
    int CenterX,
    int CenterY,
    int Scale,
    int Bias,
    int Denominator,
    int FootCenterOffset,
    int Component10Y,
    int OtherY,
    PgBodyDrawMode Mode,
    IReadOnlyList<PgSceneSourceMethod> SourceMethods);
