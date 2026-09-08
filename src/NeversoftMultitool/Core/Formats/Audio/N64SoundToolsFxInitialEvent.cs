namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFxInitialEvent(
    int ComponentIndex,
    string Basis,
    int EncodedByteLength,
    int EndOffset,
    byte? LeadingLoopCountRaw,
    N64SoundToolsFxEnvelope Envelope,
    byte PanOperandRaw,
    byte RuntimePan,
    byte VolumeOperandRaw,
    byte NoteValueRaw,
    string NoteKind,
    int LengthRaw,
    int LengthEncodingByteLength,
    string LengthMode);
