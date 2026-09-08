namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Sample rate, channels and duration of a DS wave — Nitro or <c>.hwas</c>.</summary>
public sealed record NdsAudioProbeResult(int SampleRate, int Channels, double DurationSeconds, string Format);
