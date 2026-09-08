namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record BinkAudioCarrierInfo(
    int SampleRate,
    int Channels,
    uint FrameCount,
    double DurationSeconds,
    uint LargestFrameSize,
    uint MaximumDecodedAudioSize);
