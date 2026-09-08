namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFineTuneCell(
    IReadOnlyList<byte> RawBytes,
    sbyte FineTuneCents);
