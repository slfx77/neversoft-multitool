namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One sequenced event at an absolute tick. Value carries the second data
///     byte (velocity/controller value), the 14-bit pitch-bend value, or the
///     tempo in microseconds per quarter note.
/// </summary>
public readonly record struct SeqEvent(
    long Tick,
    SeqEventType Type,
    byte Channel,
    byte Data,
    int Value);
