namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Selection within an immutable ROM snapshot, not a basename or a stored-wave number.</summary>
internal readonly record struct N64RomAudioEntryId(
    string RomSha256,
    N64RomAudioEntryKind Kind,
    int Index,
    string? CueSource = null);
