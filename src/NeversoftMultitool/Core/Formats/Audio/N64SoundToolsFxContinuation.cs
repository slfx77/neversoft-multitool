namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFxContinuation(
    string Classification,
    int RecognizedByteLength,
    int? UninterpretedAfterStopOffset,
    IReadOnlyList<byte>? UninterpretedAfterStopRaw);
