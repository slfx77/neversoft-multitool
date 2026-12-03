// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Encodes a raw GBC terrain word in a pixel without assigning collision behavior.</summary>
internal static class GbcTerrainDiagnosticColor
{
    internal static void Write(Span<byte> pixel, byte low, byte high)
    {
        // Recover the bytes modulo 256 as low = (R - 38) * 87 and high = (G - 42) * 189.
        pixel[0] = unchecked((byte)(low * 103 + 38));
        pixel[1] = unchecked((byte)(high * 149 + 42));
        pixel[2] = unchecked((byte)(low * 71 + high * 113 + 48));
        pixel[3] = 255;
    }
}
