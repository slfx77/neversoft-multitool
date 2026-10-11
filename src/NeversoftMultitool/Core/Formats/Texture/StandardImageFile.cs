using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>PNG/BMP and static GIF images decoded to unpremultiplied RGBA.</summary>
public static class StandardImageFile
{
    public const int MaximumEncodedBytes = 64 * 1024 * 1024;
    private const long MaximumPixels = 16 * 1024 * 1024;
    private static readonly DecoderOptions Options = new() { SkipMetadata = true, MaxFrames = 1 };

    public static bool IsCandidateFileName(string path)
    {
        return Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);
    }

    public static Ps2TexResult Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            if (data.Length > MaximumEncodedBytes)
            {
                return Ps2TexResult.Fail("Image exceeds the 64 MiB encoded-size limit.");
            }

            string format;
            IImageDecoder decoder;
            if (data.Length >= 8 && data[0] == 0x89 && data.AsSpan(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8))
            {
                ValidatePng(data);
                format = "PNG";
                decoder = PngDecoder.Instance;
            }
            else if (data.Length >= 26 && data.AsSpan(0, 2).SequenceEqual("BM"u8))
            {
                var declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2));
                var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10));
                if (declaredSize > data.Length || declaredSize < 26 || pixelOffset >= declaredSize)
                {
                    return Ps2TexResult.Fail("BMP file or pixel bounds are invalid.");
                }

                format = "BMP";
                decoder = BmpDecoder.Instance;
            }
            else if (data.Length >= 13 && (data.AsSpan(0, 6).SequenceEqual("GIF87a"u8) ||
                                           data.AsSpan(0, 6).SequenceEqual("GIF89a"u8)))
            {
                ValidateStaticGif(data);
                format = "GIF";
                decoder = GifDecoder.Instance;
            }
            else
            {
                return Ps2TexResult.Fail("Not a PNG, BMP, or static GIF image.");
            }

            var info = Image.Identify(Options, data);
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaximumPixels)
            {
                return Ps2TexResult.Fail("Image dimensions exceed the 16 megapixel limit.");
            }

            using var input = new MemoryStream(data, false);
            var image = ImageFrameDecoder.DecodeFirstFrame(input, decoder, Options);
            var pixels = MemoryMarshal.TryGetArray(image.Pixels, out var buffer)
                         && buffer.Offset == 0 && buffer.Array is { } owned && buffer.Count == owned.Length
                ? owned
                : image.Pixels.ToArray();
            return new Ps2TexResult([new Ps2Texture(0, image.Width, image.Height, 0, 0, pixels, format)]);
        }
        catch (Exception ex) when (ex is InvalidImageContentException or UnknownImageFormatException or
                                       InvalidDataException or NotSupportedException or ArgumentException
                                       or OverflowException)
        {
            return Ps2TexResult.Fail($"Invalid standard image: {ex.Message}");
        }
    }

    private static void ValidateStaticGif(ReadOnlySpan<byte> data)
    {
        // Walk the complete GIF block stream before the one-frame decoder, so
        // its MaxFrames limit cannot silently turn an animation into a still.
        var position = 13;
        if ((data[10] & 0x80) != 0)
        {
            position += 3 * (2 << (data[10] & 7));
        }

        var images = 0;
        while (position < data.Length)
        {
            switch (data[position++])
            {
                case 0x3B:
                    if (position != data.Length || images != 1)
                    {
                        throw new InvalidDataException("GIF must contain one image and end at its trailer.");
                    }

                    return;
                case 0x21:
                    RequireGifBytes(data, position, 1);
                    var label = data[position++];
                    if (label == 0xF9)
                    {
                        RequireGifBytes(data, position, 6);
                        if (data[position] != 4 || data[position + 5] != 0 || (data[position + 1] & 2) != 0)
                        {
                            throw new InvalidDataException("GIF graphic control is invalid or requires user input.");
                        }

                        position += 6;
                    }
                    else if (label is 0xFE or 0xFF)
                    {
                        SkipGifSubBlocks(data, ref position);
                    }
                    else
                    {
                        throw new InvalidDataException(
                            "GIF extension requires unsupported text or rendering behavior.");
                    }

                    break;
                case 0x2C:
                    if (++images > 1)
                    {
                        throw new InvalidDataException("Animated GIF requires an animation decoder.");
                    }

                    RequireGifBytes(data, position, 9);
                    var packed = data[position + 8];
                    position += 9;
                    if ((packed & 0x80) != 0)
                    {
                        position += 3 * (2 << (packed & 7));
                    }

                    RequireGifBytes(data, position, 1);
                    if (data[position++] is < 2 or > 8)
                    {
                        throw new InvalidDataException("GIF LZW code size is invalid.");
                    }

                    SkipGifSubBlocks(data, ref position);
                    break;
                default:
                    throw new InvalidDataException("GIF contains an invalid block.");
            }
        }

        throw new InvalidDataException("GIF is missing its complete trailer.");
    }

    private static void SkipGifSubBlocks(ReadOnlySpan<byte> data, ref int position)
    {
        while (true)
        {
            RequireGifBytes(data, position, 1);
            var length = data[position++];
            if (length == 0)
            {
                return;
            }

            RequireGifBytes(data, position, length);
            position += length;
        }
    }

    private static void RequireGifBytes(ReadOnlySpan<byte> data, int position, int count)
    {
        if (position < 0 || position > data.Length - count)
        {
            throw new InvalidDataException("GIF block exceeds the file bounds.");
        }
    }

    private static void ValidatePng(ReadOnlySpan<byte> data)
    {
        var position = 8;
        var hasImageData = false;
        var first = true;
        while (position <= data.Length - 12)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            if (size > data.Length - position - 12)
            {
                throw new InvalidDataException("PNG chunk exceeds the file bounds.");
            }

            var length = (int)size;
            var type = data.Slice(position + 4, 4);
            if (first && (!type.SequenceEqual("IHDR"u8) || length != 13))
            {
                throw new InvalidDataException("PNG is missing its IHDR header.");
            }

            if (Crc32.HashToUInt32(data.Slice(position + 4, length + 4)) !=
                BinaryPrimitives.ReadUInt32BigEndian(data[(position + length + 8)..]))
            {
                throw new InvalidDataException("PNG chunk failed CRC validation.");
            }

            if (type.SequenceEqual("acTL"u8))
            {
                throw new InvalidDataException("Animated PNG requires an animation decoder.");
            }

            hasImageData |= type.SequenceEqual("IDAT"u8);
            position += length + 12;
            if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || !hasImageData || position != data.Length)
                {
                    throw new InvalidDataException("PNG end chunk or image data is invalid.");
                }

                return;
            }

            first = false;
        }

        throw new InvalidDataException("PNG is missing its complete end chunk.");
    }
}
