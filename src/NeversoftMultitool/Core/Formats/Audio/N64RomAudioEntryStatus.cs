namespace NeversoftMultitool.Core.Formats.Audio;

internal enum N64RomAudioEntryStatus
{
    Playable,
    ExplicitNoPlay,
    RuntimeStateRequired,
    OutsidePinnedTable,
    NoPinnedCueMap,
    PitchLimitSilenced,
    OutputLimit,
    UnsupportedPlayback,
    Invalid
}
