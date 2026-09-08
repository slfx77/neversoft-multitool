namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record Fsb3SampleInfo(
    int Index,
    string Name,
    Fsb3AudioCodec Codec,
    int DecodedSampleCount,
    int CompressedSize,
    int SampleRate,
    int Channels,
    int LoopStart,
    int LoopEnd,
    uint Mode,
    int HeaderSize,
    long DataOffset)
{
    public double DurationSeconds => DecodedSampleCount / (double)SampleRate;
}
