namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>One authored trick and the animation slots its script plays.</summary>
/// <param name="Terminated">
///     Whether the record walk reached this trick's <c>0x07</c> terminator. False
///     means the opcode table desynchronised, which is how a mis-sized record
///     announces itself.
/// </param>
public readonly record struct TrickEntry(
    string Name,
    IReadOnlyList<int> AnimationIds,
    bool Terminated)
{
    /// <summary>Point assignments in script order.</summary>
    internal IReadOnlyList<ushort> PointValues { get; init; } = [];
}
