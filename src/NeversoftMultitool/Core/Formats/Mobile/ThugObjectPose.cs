namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugObjectPose(
    int ObjectIndex,
    int? SpriteIndex,
    int X,
    int Y,
    int Depth,
    int ScreenX,
    int ScreenY,
    byte Flags,
    byte EventFlags,
    bool Deleted,
    bool Visible);
