namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     One keyframe of a DS animation channel: a frame time, a per-key flag, and
///     either four s16 quaternion components in 4.12 (rotation) or three fx32
///     values (translation / scale).
/// </summary>
public readonly record struct NdsAnimationKey(int Time, int Flag, int V0, int V1, int V2, int V3);
