namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsEffectControlUpdate(
    int CallbackOffset,
    int ChannelFrameFixed,
    long MixerSampleOffset,
    int EnvelopeVolume,
    uint LogicalVolume,
    int SquaredVolume,
    int StartLeftGain,
    int StartRightGain,
    int TargetLeftGain,
    int TargetRightGain,
    string Kind);
