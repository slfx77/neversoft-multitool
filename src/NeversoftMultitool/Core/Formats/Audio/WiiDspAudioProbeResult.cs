namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Validated metadata for a standard Nintendo DSP-ADPCM stream.</summary>
public sealed record WiiDspAudioProbeResult(
    int SampleCount,
    int SampleRate,
    bool IsLooping,
    double DurationSeconds);
