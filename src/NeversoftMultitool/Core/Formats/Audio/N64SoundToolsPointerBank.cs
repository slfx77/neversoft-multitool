namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsPointerBank(
    int SerializedSize,
    int LogicalSize,
    uint FlagsRaw,
    IReadOnlyList<uint> WaveBankNameRaw,
    int DescriptorPointerTableOffset,
    int BaseNoteTableOffset,
    int FineTuneWorkspaceOffset,
    IReadOnlyList<N64SoundToolsWaveDescriptor> Waves,
    IReadOnlyList<N64SoundToolsBaseNote> BaseNotes,
    IReadOnlyList<byte> BaseNoteAlignmentPadding,
    IReadOnlyList<N64SoundToolsFineTuneCell> FineTuneCells,
    IReadOnlyList<byte> OuterTrailingPadding);
