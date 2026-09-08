namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One scanned asset participating in SFX ownership.</summary>
internal readonly record struct SfxScanCandidate(
    int Index,
    string EntryPath,
    byte[]? CueData = null);
