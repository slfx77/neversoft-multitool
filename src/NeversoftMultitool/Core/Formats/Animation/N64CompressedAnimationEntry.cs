namespace NeversoftMultitool.Core.Formats.Animation;

internal readonly record struct N64CompressedAnimationEntry(
    int PoolOffset,
    int FrameCount,
    int TweenFlag);
