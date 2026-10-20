using System.Buffers.Binary;
using Slfx77.Multitool.Media.Images;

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

    /// <summary>Expands original palette indices while retaining the existing index-zero color-key policy.</summary>
    /// <param name="colorKey">Whether only index zero receives transparent alpha, with its original RGB retained.</param>
    /// <returns>A separate straight RGBA image; borrowed indices and palette bytes remain unchanged.</returns>
    public byte[] DecodeRgba(bool colorKey) => DecodeRgba(colorKey, CancellationToken.None);

    /// <summary>Expands original palette indices through Shared's cancellable straight-RGBA kernel.</summary>
    /// <param name="colorKey">Whether only index zero receives transparent alpha, preserving its hidden RGB.</param>
    /// <param name="cancellationToken">Cancels before allocation, during Shared expansion, or before publication.</param>
    /// <returns>A separate completed image without changing source palette or row order.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A referenced palette entry is absent or incomplete.</exception>
    /// <exception cref="OperationCanceledException">Expansion was canceled before a complete image could be returned.</exception>
    /// <remarks>Unused palette tails and dimensions remain ignored by this public-record conversion, as before.</remarks>
    public byte[] DecodeRgba(bool colorKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pixels = new byte[Indices.Length * 4];
        if (Indices.Length == 0)
        {
            return pixels;
        }

        var palette = PaletteRgba.AsSpan();
        // Byte indices cannot address entries above 255; ignore unused incomplete trailing bytes, as before.
        palette = palette[..Math.Min(palette.Length - palette.Length % 4, 256 * 4)];
        var entries = palette.Length / 4;
        if (entries < 256)
        {
            var invalid = entries == 0 ? 0 : Indices.AsSpan().IndexOfAnyExceptInRange((byte)0, (byte)(entries - 1));
            // Keep the legacy AsSpan exception for manually constructed records with a missing referenced entry.
            if (invalid >= 0)
            {
                _ = PaletteRgba.AsSpan(Indices[invalid] * 4, 4);
            }
        }

        if (colorKey)
        {
            Span<byte> keyedPalette = stackalloc byte[256 * 4];
            palette.CopyTo(keyedPalette);
            keyedPalette[3] = 0;
            PixelBuffers.ExpandIndexedRgba(Indices, keyedPalette[..palette.Length], pixels, cancellationToken);
        }
        else
        {
            PixelBuffers.ExpandIndexedRgba(Indices, palette, pixels, cancellationToken);
        }
        return pixels;
    }
}
