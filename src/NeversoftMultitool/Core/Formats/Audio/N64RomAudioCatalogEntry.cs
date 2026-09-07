using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

internal enum N64RomAudioEntryKind { Effect, Cue }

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

/// <summary>Selection within an immutable ROM snapshot, not a basename or a stored-wave number.</summary>
internal readonly record struct N64RomAudioEntryId(
    string RomSha256,
    N64RomAudioEntryKind Kind,
    int Index,
    string? CueSource = null);

internal sealed record N64RomAudioIdentity(
    string RomSha256,
    int RomLength,
    N64SoundToolsRuntimeProfile RuntimeProfile,
    string PointerSource,
    string WaveSource,
    string FxSource);

/// <summary>PCM-free metadata. A playable silent cue remains distinct from an explicit no-play target.</summary>
internal sealed record N64RomAudioEntry(
    N64RomAudioEntryId Id,
    string Name,
    N64RomAudioEntryStatus Status,
    string? UnavailableReason,
    bool IsSilentReference,
    int SampleRateHz,
    int OutputSampleFrameCount,
    int EncodedBytes,
    int ChannelCount,
    int? EffectIndex,
    int? PointerWaveIndex,
    string? CueBankSha256,
    uint? CueAliasRaw,
    string? AliasStatus,
    string OutputRelativePath)
{
    public bool IsPlayable => Status == N64RomAudioEntryStatus.Playable;
    public double? DurationSeconds => SampleRateHz > 0 && OutputSampleFrameCount > 0
        ? OutputSampleFrameCount / (double)SampleRateHz : null;
}

/// <summary>
///     The existing isolated BFX/cue reference representation. Publication and source-path
///     protection belong to the caller; this result does not execute music or game state.
/// </summary>
internal sealed record N64RomAudioRenderResult(
    N64RomAudioEntry Entry,
    N64SoundToolsEffectPlayback Playback,
    N64SoundToolsRenderedEffect Rendered,
    N64SfxCueReferencePlayback? CueReference,
    Pcm16WavLoop? WavLoop);
