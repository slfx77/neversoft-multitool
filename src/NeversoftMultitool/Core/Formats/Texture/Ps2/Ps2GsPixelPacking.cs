// SPDX-License-Identifier: 0BSD
// Authored in November 2026 with Ps2GsVram.cs; see that file's header for how it was written.

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     How <see cref="Ps2GsVram" /> packs a pixel's four bytes into a word and widens a stored five-bit field.
/// </summary>
internal static class Ps2GsPixelPacking
{
    /// <summary>Four bytes as one stored word: red lowest, alpha highest.</summary>
    internal static uint Pack(byte r, byte g, byte b, byte a)
    {
        return r | (uint)g << 8 | (uint)b << 16 | (uint)a << 24;
    }

    /// <summary>
    ///     Five stored bits as a byte: the five bits followed by their two highest again, so 0 stays 0 and 31
    ///     becomes 255. NMT's texture decoder (<see cref="Ps2TexPixelDecoder" />) widens the same pixels this way.
    /// </summary>
    internal static byte Widen(int field)
    {
        var five = field & 0x1F;
        return (byte)((five << 3) | (five >> 2));
    }
}
