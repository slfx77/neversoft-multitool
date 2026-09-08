namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     One RIFF <c>smpl</c> forward-loop descriptor. The end is inclusive and
///     a play count of zero denotes an infinite loop.
/// </summary>
public readonly record struct Pcm16WavLoop(
    uint StartSampleFrame,
    uint EndSampleFrameInclusive,
    uint PlayCount);
