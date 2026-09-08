namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseRenderRequest(
    int ClipId,
    int Phase = 0,
    bool Mirror = false,
    bool Viewport = false,
    int PlayerX = 0,
    int PlayerY = 0,
    int CameraX = 0,
    int CameraY = 0);
