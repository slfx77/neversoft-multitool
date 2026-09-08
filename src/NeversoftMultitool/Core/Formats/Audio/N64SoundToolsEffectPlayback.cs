namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsEffectPlayback(
    int EffectIndex,
    int ComponentIndex,
    string Basis,
    uint MixerOutputRateHz,
    int LocalWaveIndex,
    ushort PointerWaveIndex,
    N64SoundToolsWaveDescriptor PointerWave,
    N64SoundToolsFxInitialEvent InitialEvent,
    N64SoundToolsFxContinuation Continuation,
    byte PointerBaseNoteRaw,
    sbyte PointerBasePitchOffsetSemitones,
    sbyte PointerFineTuneCents,
    float StaticPitchSemitones,
    float CalculatedPitchRatio,
    float RuntimePitchRatio,
    bool VelocitySilencedByPitchLimit,
    double EffectiveStoredPcmRateHz,
    int NearestWavRateHz,
    double WavRateRepresentationErrorHz,
    string StoredLoopMode,
    N64SoundToolsEffectControlTimeline ControlTimeline);
