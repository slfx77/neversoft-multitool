namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFxComponent(
    int Index,
    int FxDataOffset,
    int DefaultPriority,
    IReadOnlyList<byte> OpaqueData);
