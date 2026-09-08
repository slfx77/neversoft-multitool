namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFxEnvelope(
    byte SpeedRaw,
    byte InitialVolumeRaw,
    byte AttackSpeedRaw,
    byte PeakVolumeRaw,
    byte DecaySpeedRaw,
    byte SustainVolumeRaw,
    byte ReleaseSpeedRaw);
