namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsBaseNote(
    byte Raw,
    sbyte CoarseTuneRawSigned,
    sbyte RuntimeBasePitchOffsetSemitones);
