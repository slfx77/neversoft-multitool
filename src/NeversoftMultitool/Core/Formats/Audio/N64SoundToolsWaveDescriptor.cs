namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsWaveDescriptor(
    int Index,
    int DescriptorOffset,
    uint WaveBase,
    uint WaveLength,
    byte TypeRaw,
    byte FlagsRaw,
    ushort PadRaw,
    uint LoopOffset,
    uint BookOffset,
    IReadOnlyList<byte> DescriptorPaddingRaw,
    N64SoundToolsAdpcmBook Book,
    N64SoundToolsAdpcmLoop? Loop,
    IReadOnlyList<byte> DescriptorAlignmentPadding);
