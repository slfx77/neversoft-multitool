namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsEffectControlTimeline(
    string Basis,
    int VideoRefreshHz,
    int ChannelTempoFixed,
    int MixerCallbackStepSamples,
    int MixerMicroframeSampleCount,
    int MixerRampSampleCount,
    byte RuntimePan,
    int? ActiveCallbackCount,
    long? StopMixerSampleOffset,
    long? RepeatMixerSampleCount,
    long? SettledMixerSampleOffset,
    IReadOnlyList<N64SoundToolsEffectControlUpdate> ControlUpdates);
