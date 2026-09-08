namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Metadata for a late-generation compound-suffix audio asset.</summary>
public sealed record LatePlatformAudioProbeResult(
    LatePlatformAudioKind Kind,
    int? SampleRate,
    int? Channels,
    double? DurationSeconds,
    int FrameOrPacketCount,
    long? TimelineSampleCount,
    int? LoopCount = null,
    string? CodecName = null);
