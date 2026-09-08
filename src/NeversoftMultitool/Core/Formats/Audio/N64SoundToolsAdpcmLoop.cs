namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsAdpcmLoop(
    uint Start,
    uint End,
    uint CountRaw,
    IReadOnlyList<short> State);
