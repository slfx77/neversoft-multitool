using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Original bank-2 58F2 integer span-position calculation, including its bank-4
///     lookup table. This computes D7C0 only; it does not advance actor movement.
/// </summary>
public sealed class GbcThps3SpanPosition
{
    public const int SupportedRomBytes = 1048576;
    public const string SupportedSha256 = GbcThps3SpriteCatalog.SupportedSha256;

    public const string CoordinatePolicy =
        "Original 5926 subtracts the world anchor from x and y-13 with 16-bit wrap; negative wrapped y is clamped to zero, negative wrapped x becomes its unsigned magnitude. Source 12BA/12F5 reduces both magnitudes together and reads bank4's 128x128 table. No floating point angle or curve is substituted.";

    public const string ResultPolicy =
        "Original 58D8 orients the table-derived angle about 0x0200; 58F2 multiplies by the authored span32/48/72 with 16-bit wrap and writes D7C0..D7C1. This explicit call does not execute movement, dynamic maps, controllers or a hardware clock.";

    private readonly byte[] _consumer;
    private readonly byte[] _math;
    private readonly byte[] _table;

    private GbcThps3SpanPosition(byte[] rom)
    {
        _table = rom.AsSpan(0x10000, 16384).ToArray();
        _math = rom.AsSpan(0x12ba, 158).ToArray();
        _consumer = rom.AsSpan(0x98d8, 141).ToArray();
        TableSource = MakeSource("lookupTable", 4, 0x4000, 0x10000, _table);
        MathSource = MakeSource("math", 0, 0x12ba, 0x12ba, _math);
        ConsumerSource = MakeSource("spanPosition", 2, 0x58d8, 0x98d8, _consumer);
    }

    public string RomSha256 => SupportedSha256;
    public Source TableSource { get; }
    public Source MathSource { get; }
    public Source ConsumerSource { get; }

    public static GbcThps3SpanPosition Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != SupportedRomBytes)
        {
            throw new InvalidDataException("THPS3 span math requires the verified 1 MiB cartridge");
        }

        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256)
        {
            throw new InvalidDataException("Unsupported THPS3 span-math cartridge hash");
        }

        token.ThrowIfCancellationRequested();
        return new GbcThps3SpanPosition(snapshot);
    }

    public byte[] ReadTable()
    {
        return (byte[])_table.Clone();
    }

    public byte[] ReadMathSource()
    {
        return (byte[])_math.Clone();
    }

    public byte[] ReadConsumerSource()
    {
        return (byte[])_consumer.Clone();
    }

    /// <summary>Explicit native D79D/D7A0, D7BC/D7BE, D7BA/D7BB inputs.</summary>
    public Result Evaluate(ushort worldX, ushort worldY, ushort anchorX, ushort anchorY,
        byte span, byte orientation, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (span is not (32 or 48 or 72))
        {
            throw new ArgumentOutOfRangeException(nameof(span), "Span must belong to an authored larger-class family");
        }

        if (orientation > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }

        var dx = unchecked((ushort)(worldX - anchorX));
        var dy = unchecked((ushort)(worldY - 13 - anchorY));
        var negativeX = (dx & 0x8000) != 0;
        var magnitudeX = negativeX ? unchecked((ushort)-dx) : dx;
        var magnitudeY = (ushort)((dy & 0x8000) != 0 ? 0 : dy);
        var x = (int)magnitudeX;
        var y = (int)magnitudeY;
        // 12F5 tests both axes before reducing the full words, then 1305 tests
        // their low bytes before reducing those. Axis handling preserves the
        // original zero/sign precedence, including a magnitude lost to shifts.
        while (x != 0 && y != 0 && (x > 255 || y > 255))
        {
            x >>= 1;
            y >>= 1;
        }

        while (x != 0 && y != 0 && (x > 128 || y > 128))
        {
            x >>= 1;
            y >>= 1;
        }

        Source? source = null;
        byte? value = null;
        ushort angle;
        if (x == 0)
        {
            angle = 512;
        }
        else if (y == 0)
        {
            angle = (ushort)(negativeX ? 768 : 256);
        }
        else
        {
            var offset = (x - 1) * 128 + y - 1;
            value = _table[offset];
            source = MakeSource("angleSample", 4, (ushort)(0x4000 + offset), 0x10000 + offset,
                _table.AsSpan(offset, 1));
            angle = (ushort)(negativeX ? 512 + value.Value : 512 - value.Value);
        }

        var oriented = unchecked((ushort)(orientation == 0 ? 512 - angle : angle - 512));
        var position = unchecked((ushort)(oriented * span));
        return new Result(worldX, worldY, anchorX, anchorY, span, orientation, dx, dy, negativeX,
            magnitudeX, magnitudeY, source, value, angle, oriented, position);
    }

    /// <summary>Use exactly the anchor produced by original 584A's class/local inputs.</summary>
    public Result Evaluate(GbcThps3Collision.AnchorResult anchor, ushort worldX, ushort worldY,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (anchor != GbcThps3Collision.ReconstructAnchor(anchor.Class, anchor.InputX, anchor.InputY))
        {
            throw new ArgumentException("Anchor fields differ from the original class/local reconstruction",
                nameof(anchor));
        }

        return Evaluate(worldX, worldY, anchor.BC, anchor.DE, anchor.Span, anchor.Orientation, token);
    }

    private static Source MakeSource(string role, byte bank, ushort address, int offset, ReadOnlySpan<byte> bytes)
    {
        return new Source(role, bank, address, offset, bytes.Length, Hash(bytes));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record Source(string Role, byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256);

    public sealed record Result(
        ushort WorldX,
        ushort WorldY,
        ushort AnchorX,
        ushort AnchorY,
        byte Span,
        byte Orientation,
        ushort DeltaX,
        ushort DeltaY,
        bool NegativeX,
        ushort MagnitudeX,
        ushort MagnitudeY,
        Source? LookupSource,
        byte? TableValue,
        ushort RawAngle,
        ushort OrientedAngle,
        ushort PositionD7C0);
}
