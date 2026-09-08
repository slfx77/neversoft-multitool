namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationClip(
    int ClipId,
    int ClipOffset,
    int BaseDuration,
    int SpeedCoefficient,
    int AdjustmentFactor,
    int Duration,
    int Mode);
