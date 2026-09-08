namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     ROM-executable provenance for the global Nintendo Sound Tools mixer output.
///     This is deliberately separate from PTR/WBK wave metadata: it is not an
///     authored per-wave rate and does not select a cue, pitch, or loop schedule.
/// </summary>
internal sealed record N64SoundToolsRuntimeProfile(
    string BootSha256,
    byte RomCountryCodeRaw,
    int VideoClockRomOffset,
    string AiRoutineSha256,
    int AiRoutineRomOffset,
    int AiRoutineLength,
    N64SoundToolsMixerProfile MixerProfile);
