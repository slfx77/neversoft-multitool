using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Uncompressed 8-bit BMP texture with palette-index-zero colour key.</summary>
public sealed record MascotCapsuleTexture(int Width, int Height, byte[] Indices, byte[] PaletteRgba)
{
    public static MascotCapsuleTexture Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 54 or > 4 * 1024 * 1024 || !data[..2].SequenceEqual("BM"u8)
                                                     || BinaryPrimitives.ReadUInt32LittleEndian(data[14..]) != 40
                                                     || BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) != 1
                                                     || BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) != 8
                                                     || BinaryPrimitives.ReadUInt32LittleEndian(data[30..]) != 0)
        {
            throw new InvalidDataException("Mascot texture requires an uncompressed 8-bit BMP with a 40-byte DIB");
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
        var pixels = BinaryPrimitives.ReadUInt32LittleEndian(data[10..]);
        var width = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(data[22..]);
        var colors = BinaryPrimitives.ReadUInt32LittleEndian(data[46..]);
        if (colors == 0)
        {
            colors = 256;
        }

        if (size > data.Length || size < 54 || width is < 1 or > 4096 || height is < 1 or > 4096
            || (long)width * height > 4 * 1024 * 1024 || colors is < 1 or > 256
            || pixels < 54 + colors * 4 || pixels >= size || pixels >= data.Length)
        {
            throw new InvalidDataException("Invalid Mascot BMP dimensions, palette or pixel bounds");
        }

        var stride = (width + 3) & ~3;
        if (pixels + (long)height * stride > size)
        {
            throw new InvalidDataException("Truncated Mascot BMP pixel rows");
        }

        var palette = new byte[colors * 4];
        for (var i = 0; i < colors; i++)
        {
            palette[i * 4] = data[54 + i * 4 + 2];
            palette[i * 4 + 1] = data[54 + i * 4 + 1];
            palette[i * 4 + 2] = data[54 + i * 4];
            palette[i * 4 + 3] = 255;
        }

        var indices = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = data.Slice((int)pixels + (height - 1 - y) * stride, width);
            if (row.ContainsAnyExceptInRange((byte)0, (byte)(colors - 1)))
            {
                throw new InvalidDataException("Mascot BMP references an absent palette colour");
            }

            row.CopyTo(indices.AsSpan(y * width));
        }

        return new MascotCapsuleTexture(width, height, indices, palette);
    }

    public byte[] DecodeRgba(bool colorKey)
    {
        var pixels = new byte[Indices.Length * 4];
        for (var i = 0; i < Indices.Length; i++)
        {
            PaletteRgba.AsSpan(Indices[i] * 4, 4).CopyTo(pixels.AsSpan(i * 4));
            if (colorKey && Indices[i] == 0)
            {
                pixels[i * 4 + 3] = 0;
            }
        }

        return pixels;
    }
}
