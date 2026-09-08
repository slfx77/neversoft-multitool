namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64SoundToolsMixerProfile(
    string Scope,
    string VideoStandard,
    uint VideoClockHz,
    uint RequestedRateHz,
    uint AiDacRateDivisor,
    uint AiDacRateRegisterValue,
    uint AiFrequencyReturnHz);
