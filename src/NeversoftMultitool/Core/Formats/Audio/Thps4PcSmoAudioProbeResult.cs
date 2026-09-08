namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Metadata for one THPS4-PC <c>.smo</c> Bink-DCT soundtrack.</summary>
public sealed record Thps4PcSmoAudioProbeResult(
    int SampleRate,
    int Channels,
    uint FrameCount,
    double DurationSeconds,
    uint LargestFrameSize,
    uint MaximumDecodedAudioSize);
