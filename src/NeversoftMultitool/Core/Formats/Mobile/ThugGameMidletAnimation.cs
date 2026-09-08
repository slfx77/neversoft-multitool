namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletAnimation(
    int Index,
    int AnimationIndex,
    int Facing,
    int StartWord,
    IReadOnlyList<ThugGameMidletAnimationStep> Steps,
    int CycleStartStep,
    int LoopWordOffset,
    int LoopDelta);
