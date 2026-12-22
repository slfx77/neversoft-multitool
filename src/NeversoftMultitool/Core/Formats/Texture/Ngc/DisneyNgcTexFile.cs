// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Texture.Ngc;

/// <summary>
///     The textures (<c>.tex.ngc</c>) and pictures (<c>.img.ngc</c>) of Disney's Extreme Skate Adventure for the GameCube. The
///     loader of the textures is still in the source of Underground (<c>p_nxtexture.cpp</c>). A texture with a transparency of its
///     own has that as a second picture, or uses the one of another texture. Its rows run like those of the Xbox textures.
/// </summary>
internal static class DisneyNgcTexFile
{
    private const int HeaderSize = 8;
    private const int EntrySize = 24;
    private const int PictureHeaderSize = 36;
    private const uint PictureVersion = 2;
    private const uint PictureMark = 0x0012FF5C;
    private const uint OtherPictureMark = 0xCCCCCCCC;
    private const int MaximumLevels = 8;
    private const int MaximumSize = 1024;

    private enum Kind
    {
        Compressed,
        CompressedWithAlpha,
        Direct
    }

    /// <summary>Whether a file is a list of these textures.</summary>
    /// <param name="data">The file, or its beginning.</param>
    internal static bool IsDictionary(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && Word(data, 0) == 1 && Word(data, 4) <= ushort.MaxValue &&
        (data.Length < HeaderSize + EntrySize || Word(data, 4) == 0 ||
         Word(data, 12) is > 0 and <= MaximumSize && Word(data, 16) is > 0 and <= MaximumSize && Word(data, 20) is > 0 and <= MaximumLevels);

    /// <summary>Whether a file is one of these pictures.</summary>
    /// <param name="data">The file, or its beginning.</param>
    internal static bool IsPicture(ReadOnlySpan<byte> data) =>
        data.Length > PictureHeaderSize && Word(data, 0) == PictureVersion && Word(data, 4) is PictureMark or OtherPictureMark;

    /// <summary>Reads the textures or the picture of a file.</summary>
    /// <param name="data">The file.</param>
    internal static Ps2TexResult Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            return new Ps2TexResult(IsPicture(data) ? [ReadPicture(data)] : ReadDictionary(data));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException)
        {
            return Ps2TexResult.Fail(error.Message);
        }
    }

    private static List<Ps2Texture> ReadDictionary(ReadOnlySpan<byte> data)
    {
        if (!IsDictionary(data))
        {
            throw new InvalidDataException("This is not a list of textures.");
        }

        var count = (int)Word(data, 4);
        var textures = new List<Ps2Texture>(count);
        var alphas = new List<byte[]?>(count);
        var shared = new List<(int Texture, int Channel, int Owner)>();
        var at = HeaderSize;
        for (var i = 0; i < count; i++)
        {
            var entry = Take(data, ref at, EntrySize);
            var (width, height, levels, format) = ((int)Word(entry, 4), (int)Word(entry, 8), (int)Word(entry, 12), Word(entry, 16));
            var kind = (Kind)(format & byte.MaxValue);
            if (width is < 1 or > MaximumSize || height is < 1 or > MaximumSize || levels is < 1 or > MaximumLevels || kind > Kind.Direct)
            {
                throw new InvalidDataException($"Texture {i} has {width} x {height} pixels, {levels} levels and format 0x{format:X}.");
            }

            var pixels = kind == Kind.Direct
                ? NgcTexRgba8Decoder.DecodeToRgba(ReadLevels(data, ref at, levels), width, height)
                : NgcTexCmprDecoder.DecodeToRgba(ReadLevels(data, ref at, levels), width, height);
            var channel = (int)(format >> 8 & byte.MaxValue);
            byte[]? alpha = null;
            if (kind == Kind.CompressedWithAlpha && channel == 0)
            {
                alpha = NgcTexCmprDecoder.DecodeToRgba(ReadLevels(data, ref at, levels), width, height);
            }
            else if (kind == Kind.CompressedWithAlpha)
            {
                shared.Add((i, channel, (int)(format >> 16)));
            }

            alphas.Add(alpha);
            var checksum = Word(entry, 0);
            textures.Add(new Ps2Texture(checksum, width, height, 0, 0, pixels, QbKey.QbKey.TryResolve(checksum)));
            if (alpha is not null)
            {
                SetAlpha(pixels, alpha, 1);
            }
        }

        foreach (var (texture, channel, owner) in shared)
        {
            // The game takes red for 1, blue for 2 and green for everything else.
            var alpha = owner < alphas.Count ? alphas[owner] : null;
            if (alpha is null || textures[owner].Width != textures[texture].Width || textures[owner].Height != textures[texture].Height)
            {
                throw new InvalidDataException($"Texture {texture} uses the transparency of texture {owner}, which does not have one for it.");
            }

            SetAlpha(textures[texture].Pixels!, alpha, channel switch { 1 => 0, 2 => 2, _ => 1 });
        }

        if (at != data.Length)
        {
            throw new InvalidDataException($"The file has {data.Length - at} bytes behind its textures.");
        }

        return textures;
    }

    private static Ps2Texture ReadPicture(ReadOnlySpan<byte> data)
    {
        var (width, height) = ((int)Word(data, 8), (int)Word(data, 12));
        var (storedWidth, storedHeight) = ((int)Word(data, 24), (int)Word(data, 28));
        if (storedWidth is < 1 or > MaximumSize || storedHeight is < 1 or > MaximumSize ||
            width < 1 || width > storedWidth || height < 1 || height > storedHeight)
        {
            throw new InvalidDataException($"The picture has {width} x {height} of {storedWidth} x {storedHeight} pixels.");
        }

        var body = data[PictureHeaderSize..];
        var area = (storedWidth + 7 & ~7) * (storedHeight + 7 & ~7);
        byte[] pixels;
        if (body.Length == area / 2 || body.Length == area)
        {
            pixels = NgcTexCmprDecoder.DecodeToRgba(body[..(area / 2)], storedWidth, storedHeight);
            if (body.Length == area)
            {
                SetAlpha(pixels, NgcTexCmprDecoder.DecodeToRgba(body[(area / 2)..], storedWidth, storedHeight), 1);
            }
        }
        else if (body.Length == (storedWidth + 3 & ~3) * (storedHeight + 3 & ~3) * 4)
        {
            pixels = NgcTexRgba8Decoder.DecodeToRgba(body, storedWidth, storedHeight);
        }
        else if (body.Length == (width + 7 & ~7) * (height + 3 & ~3) + NgcTexC8Decoder.PaletteBytes)
        {
            // The pictures for the memory card have colors in a list behind them, and are no larger than they are shown.
            (storedWidth, storedHeight) = (width, height);
            pixels = NgcTexC8Decoder.DecodeToRgba(body, width, height);
        }
        else
        {
            throw new InvalidDataException($"The picture has {body.Length} bytes for {storedWidth} x {storedHeight} pixels.");
        }

        NgcTexFile.FlipRows(pixels, storedWidth, storedHeight);
        var picture = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            pixels.AsSpan(y * storedWidth * 4, width * 4).CopyTo(picture.AsSpan(y * width * 4));
        }

        return new Ps2Texture(0, width, height, 0, 0, picture);
    }

    // Each level has its size in front of it. The first one is the whole picture.
    private static ReadOnlySpan<byte> ReadLevels(ReadOnlySpan<byte> data, scoped ref int at, int count)
    {
        ReadOnlySpan<byte> first = default;
        for (var level = 0; level < count; level++)
        {
            var size = Word(Take(data, ref at, 4), 0);
            var pixels = Take(data, ref at, size);
            first = level == 0 ? pixels : first;
        }

        return first;
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, scoped ref int at, uint size)
    {
        if (size > data.Length - at)
        {
            throw new InvalidDataException($"The file ends at 0x{data.Length:X}, before its textures do.");
        }

        var part = data.Slice(at, (int)size);
        at += (int)size;
        return part;
    }

    private static void SetAlpha(byte[] pixels, byte[] alpha, int channel)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 3] = alpha[i + channel];
        }
    }

    private static uint Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
}
