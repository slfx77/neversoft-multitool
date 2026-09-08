namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     A 42-byte frontend timeline key: nine floats, one raw 16-bit value, and
///     one trailing float. The unusual unaligned final float is intentional.
/// </summary>
internal sealed class Thps2XFrontendAnimKey
{
    public required int SerializedOffset { get; init; }
    public required float[] Values { get; init; }
    public required ushort RawUnknown16 { get; init; }
    public required float TrailingValue { get; init; }
}
