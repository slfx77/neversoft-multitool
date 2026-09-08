namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8AnimationSample(
    int Order,
    int ElapsedMilliseconds,
    int PathMilliseconds,
    int UnwrappedPhase,
    int RequestedPhase,
    int NormalizedPhase,
    int PlayerX,
    int PlayerY,
    bool Mirror);
