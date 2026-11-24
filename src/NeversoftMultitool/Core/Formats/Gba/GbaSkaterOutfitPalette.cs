using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>The original material-to-ramp bindings for a single THPS2 skater outfit.</summary>
internal sealed class GbaSkaterOutfitPalette(byte[] bindings, byte[] colors)
{
    internal const int MaterialCount = 46;
    internal const int ShadeCount = 12;
    internal const int MiddleShade = 6;

    /// <summary>Reads one dark-to-light shade as display RGBA from OBJ palette entries 100 through 255.</summary>
    internal byte[] ReadColor(int material, int shade)
    {
        var paletteEntry = Math.Clamp(2 * bindings[material] + shade, 100, 255);
        var color = BinaryPrimitives.ReadUInt16LittleEndian(colors.AsSpan((paletteEntry - 100) * 2));
        return [Expand5(color), Expand5(color >> 5), Expand5(color >> 10), 255];
    }

    private static byte Expand5(int value)
    {
        var channel = value & 31;
        return (byte)((channel << 3) | (channel >> 2));
    }
}
