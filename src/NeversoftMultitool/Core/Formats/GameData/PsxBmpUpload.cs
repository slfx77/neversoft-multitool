// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>An 8-bit BMP as THPS2 uploads it: texels from the top row down and a 256-entry 15-bit palette.</summary>
/// <param name="Width">The width the file states.</param>
/// <param name="Height">The height the file states.</param>
/// <param name="Texels">Width × height palette indices, top row first.</param>
/// <param name="Palette">256 PlayStation colours.</param>
internal sealed record PsxBmpUpload(int Width, int Height, byte[] Texels, ushort[] Palette)
{
    private const int HeaderSize = 0x36;
    private const int PaletteEntries = 256;

    /// <summary>Converts a BMP the way DownloadBMP does (THPS2 MAIN.cpp, 0x800337A0).</summary>
    /// <remarks>
    ///     The game reads the width, height and colour count at 0x12, 0x16 and 0x2E (0 meaning 256), the palette
    ///     at 0x36 and the pixels straight after it, bottom row first in rows padded to four bytes. A palette entry
    ///     with red and blue above 247 and no green becomes 0 (transparent); one that is black after dropping three
    ///     bits becomes 0x8000 (opaque black); any other is (b &gt;&gt; 3) &lt;&lt; 10 | (g &gt;&gt; 3) &lt;&lt; 5 |
    ///     r &gt;&gt; 3. Entries past the colour count are left as they were in the game's stack buffer; here they
    ///     are 0. Only 8-bit files are accepted, since the game uploads every file as one byte per texel.
    /// </remarks>
    /// <exception cref="ThpsCreateAssemblyException">The file is not an 8-bit BMP or is shorter than it states.</exception>
    internal static PsxBmpUpload Read(ReadOnlySpan<byte> file, string name)
    {
        if (file.Length < HeaderSize || file[0] != (byte)'B' || file[1] != (byte)'M' ||
            BinaryPrimitives.ReadUInt16LittleEndian(file[0x1C..]) != 8)
        {
            throw new ThpsCreateAssemblyException($"{name} is not an 8-bit BMP.");
        }

        int width = BinaryPrimitives.ReadUInt16LittleEndian(file[0x12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(file[0x16..]);
        int colours = BinaryPrimitives.ReadUInt16LittleEndian(file[0x2E..]);
        colours = colours == 0 ? PaletteEntries : colours;
        var stride = (width + 3) & ~3;
        var pixels = HeaderSize + (colours * 4);
        if (colours > PaletteEntries || width == 0 || height == 0 || pixels + ((long)stride * height) > file.Length)
        {
            throw new ThpsCreateAssemblyException($"{name} is shorter than the image it describes.");
        }

        var palette = new ushort[PaletteEntries];
        for (var i = 0; i < colours; i++)
        {
            var entry = file.Slice(HeaderSize + (i * 4), 3);
            int b = entry[0], g = entry[1], r = entry[2];
            palette[i] = (b, g, r) switch
            {
                ( > 247, 0, > 247) => (ushort)0,
                ( < 8, < 8, < 8) => (ushort)0x8000,
                _ => (ushort)(((b >> 3) << 10) + ((g >> 3) << 5) + (r >> 3))
            };
        }

        var texels = new byte[width * height];
        for (var row = 0; row < height; row++)
        {
            file.Slice(pixels + (row * stride), width).CopyTo(texels.AsSpan((height - 1 - row) * width));
        }

        return new PsxBmpUpload(width, height, texels, palette);
    }
}
