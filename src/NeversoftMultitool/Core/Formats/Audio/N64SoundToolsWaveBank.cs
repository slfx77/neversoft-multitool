namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsWaveBank(
    int SerializedSize,
    IReadOnlyList<byte[]> WaveAlignmentPadding,
    IReadOnlyList<byte> TrailingPadding);
