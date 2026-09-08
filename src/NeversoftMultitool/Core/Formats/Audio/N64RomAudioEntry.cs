namespace NeversoftMultitool.Core.Formats.Audio;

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
        ? OutputSampleFrameCount / (double)SampleRateHz
        : null;
}
