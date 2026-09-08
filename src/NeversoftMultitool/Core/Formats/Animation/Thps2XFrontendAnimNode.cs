namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     One structurally nested frontend timeline node. The twelve base floats,
///     the following 32-bit value, and the key values remain deliberately
///     semantic-free: their serialized grammar is proven, but their complete
///     runtime meaning is not.
/// </summary>
internal sealed class Thps2XFrontendAnimNode
{
    public required int SerializedOffset { get; init; }
    public required int SerializedSize { get; init; }
    public required string Name { get; init; }
    public required float[] BaseValues { get; init; }
    public required uint RawUnknown32 { get; init; }
    public required Thps2XFrontendAnimKey[] Keys { get; init; }
    public required Thps2XFrontendAnimNode[] Children { get; init; }
    public required string ClosingName { get; init; }
}
