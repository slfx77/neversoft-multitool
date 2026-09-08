namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Sample rate, channel count, and duration of a THUG2 PC <c>.snd</c> sound.</summary>
public sealed record Thug2PcSndProbeResult(int SampleRate, int Channels, double DurationSeconds);
