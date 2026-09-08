namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One raw 16-byte big-endian N64 cue record. Field names deliberately end
///     in <c>Raw</c>: parsing does not authorize applying falloff or volume,
///     resolving the alias, scheduling a loop, or executing playback.
/// </summary>
public sealed record N64SfxCueRecord(
    int Index,
    int Offset,
    byte LoopFlagRaw,
    byte ProgramRaw,
    byte CategoryRaw,
    byte NoteRaw,
    ushort FalloffRaw,
    ushort VolumeRaw,
    uint AliasRaw,
    IReadOnlyList<byte> PadRaw,
    IReadOnlyList<byte> RecordRaw);
