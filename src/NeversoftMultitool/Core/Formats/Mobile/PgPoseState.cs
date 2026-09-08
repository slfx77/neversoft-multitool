namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgPoseState(
    int ClipId,
    int Phase = 0,
    bool Mirror = false,
    int X = 0,
    int Y = 0,
    int CameraX = 0,
    int CameraY = 0);
