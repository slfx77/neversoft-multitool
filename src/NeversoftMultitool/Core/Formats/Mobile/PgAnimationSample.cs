namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAnimationSample(
    int Order,
    int ElapsedMilliseconds,
    int ActionDuration,
    int ClipOrdinal,
    int ClipId,
    int ClipStart,
    int ClipEnd,
    int RequestedPhase,
    int NormalizedPhase,
    int MotionPhase,
    int MotionX,
    int MotionY,
    int PlayerX,
    int PlayerY,
    bool Mirror);
