namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsRenderedEffect(
    string Basis,
    string Fidelity,
    int SampleRateHz,
    int ChannelCount,
    short[] InterleavedPcm16,
    N64SoundToolsEffectRenderPlan Plan,
    N64SoundToolsEffectControlTimeline ControlTimeline);
