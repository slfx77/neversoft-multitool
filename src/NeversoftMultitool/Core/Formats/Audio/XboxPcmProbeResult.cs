namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Sample rate, channel count and duration of a <c>.pcm</c> sound.</summary>
public sealed record XboxPcmProbeResult(int SampleRate, int Channels, double DurationSeconds);
