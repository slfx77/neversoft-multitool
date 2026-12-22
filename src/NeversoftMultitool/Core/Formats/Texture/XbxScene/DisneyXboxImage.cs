// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ngc;

namespace NeversoftMultitool.Core.Formats.Texture.XbxScene;

/// <summary>
///     The pictures (<c>.img.xbx</c>) of Disney's Extreme Skate Adventure for the Xbox. Their stored size is given as powers of two,
///     and the size that is shown comes later. Rows run from the bottom to the top. The shown rows are the last ones of the stored.
/// </summary>
/// <remarks>
///     A few small pictures without a palette, of food and of spray, were written wrongly by the tools of the game: some of their
///     pixels are missing from the file. They come out the way that they are stored.
/// </remarks>
internal static class DisneyXboxImage
{
    private const int HeaderSize = 32;
    private const uint Version = 2;
    private const uint Mark = 0xCCCCCCCC;
    private const uint MaximumPower = 12;
    private const int RowAlignment = 16;

    /// <summary>Whether a file is such a picture.</summary>
    /// <param name="data">The file, or its beginning.</param>
    internal static bool IsImage(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && Word(data, 0) == Version && Word(data, 4) == Mark && Word(data, 8) <= MaximumPower &&
        Word(data, 12) <= MaximumPower;

    /// <summary>Reads the picture.</summary>
    /// <param name="data">The file.</param>
    /// <exception cref="InvalidDataException">The file does not hold all of its picture.</exception>
    internal static Ps2Texture Read(ReadOnlySpan<byte> data)
    {
        var (width, height) = (BinaryPrimitives.ReadUInt16LittleEndian(data[24..]), BinaryPrimitives.ReadUInt16LittleEndian(data[26..]));
        var paletteSize = Word(data, 28);
        if (width == 0 || height == 0 || paletteSize % 4 != 0 || paletteSize > data.Length - HeaderSize)
        {
            throw new InvalidDataException($"The picture has a size of {width}x{height} and a palette of {paletteSize} bytes.");
        }

        var palette = data.Slice(HeaderSize, (int)paletteSize);
        var stored = data[(HeaderSize + palette.Length)..];
        var pixels = palette.IsEmpty
            ? ReadColours(stored, width, height)
            : ReadIndices(stored, palette, (1 << (int)Word(data, 8), 1 << (int)Word(data, 12)), width, height);
        NgcTexFile.FlipRows(pixels, width, height);
        return new Ps2Texture(0, width, height, 0, 0, pixels);
    }

    private static byte[] ReadColours(ReadOnlySpan<byte> stored, int width, int height)
    {
        var row = (width + RowAlignment - 1) / RowAlignment * RowAlignment;
        if (row * height * 4 > stored.Length && width * height * 4 <= stored.Length)
        {
            row = width;
        }

        if (row * height * 4 > stored.Length)
        {
            throw new InvalidDataException("The picture ends before its last row does.");
        }

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                Copy(stored[((y * row + x) * 4)..], pixels.AsSpan((y * width + x) * 4));
            }
        }

        return pixels;
    }

    private static byte[] ReadIndices(ReadOnlySpan<byte> stored, ReadOnlySpan<byte> palette, (int Width, int Height) size, int width, int height)
    {
        if (width > size.Width || height > size.Height || size.Width * size.Height > stored.Length)
        {
            throw new InvalidDataException($"The picture shows {width}x{height} of {size.Width}x{size.Height}, and has {stored.Length} pixels.");
        }

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var colour = stored[XbxImgFile.MortonIndex(x, y + size.Height - height, size.Width, size.Height)] * 4;
                if (colour < palette.Length)
                {
                    Copy(palette[colour..], pixels.AsSpan((y * width + x) * 4));
                }
            }
        }

        return pixels;
    }

    private static void Copy(ReadOnlySpan<byte> colour, Span<byte> pixel) =>
        (pixel[0], pixel[1], pixel[2], pixel[3]) = (colour[2], colour[1], colour[0], colour[3]);

    private static uint Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
