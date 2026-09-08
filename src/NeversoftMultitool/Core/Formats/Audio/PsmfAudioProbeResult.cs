namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record PsmfAudioProbeResult(
    bool HasAudio,
    byte PrivateStreamId,
    int PacketCount,
    int FrameCount,
    int FrameSize,
    int SampleRate,
    int Channels,
    double DurationSeconds)
{
    internal static PsmfAudioProbeResult Empty { get; } = new(false, 0, 0, 0, 0, 0, 0, 0);
}
