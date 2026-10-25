using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>PNG/BMP and static GIF images decoded to unpremultiplied RGBA.</summary>
public static class StandardImageFile
{
    public const int MaximumEncodedBytes = 64 * 1024 * 1024;
    private const int MaximumPixels = 16 * 1024 * 1024;

    public static bool IsCandidateFileName(string path)
    {
        return Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Preserves the byte-array entry point without copying the caller's encoded storage.</summary>
    /// <param name="data">The existing encoded image, borrowed only until decoding finishes.</param>
    /// <returns>The existing independent RGBA result or strict image-policy diagnostic.</returns>
    public static Ps2TexResult Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var input = new MemoryStream(data, false);
        return Parse(input);
    }

    /// <summary>Decodes a bounded PNG, BMP or static GIF through Shared without copying its encoded payload.</summary>
    /// <param name="input">Borrowed readable, seekable image at its first byte; its position and ownership are preserved.</param>
    /// <param name="cancellationToken">Cancels validation, decoder reads and returned pixel publication.</param>
    /// <returns>The existing owned RGBA result or the existing format/policy diagnostic.</returns>
    /// <remarks>The caller retains and serializes the source throughout this synchronous operation.</remarks>
    public static Ps2TexResult Parse(Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        using var observed = new SourceReadObservationStream(input, allowSeek: true);
        try
        {
            if (!input.CanRead || !input.CanSeek)
            {
                throw new NotSupportedException("Standard image decoding requires a readable, seekable stream.");
            }
            var length = observed.Length - observed.Position;
            if (length > MaximumEncodedBytes)
            {
                return Ps2TexResult.Fail("Image exceeds the 64 MiB encoded-size limit.");
            }
            using var data = new BorrowedReadOnlyRangeStream(observed, observed.Position, length, cancellationToken);
            Span<byte> header = stackalloc byte[26];
            data.ReadExactly(header[..(int)Math.Min(data.Length, header.Length)]);
            data.Position = 0;

            string format;
            if (data.Length >= 8 && header[0] == 0x89 && header.Slice(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8))
            {
                ValidatePng(data);
                format = "PNG";
            }
            else if (data.Length >= 26 && header[..2].SequenceEqual("BM"u8))
            {
                var declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(header[2..]);
                var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[10..]);
                if (declaredSize > data.Length || declaredSize < 26 || pixelOffset >= declaredSize)
                {
                    return Ps2TexResult.Fail("BMP file or pixel bounds are invalid.");
                }

                format = "BMP";
            }
            else if (data.Length >= 13 && (header[..6].SequenceEqual("GIF87a"u8) ||
                                           header[..6].SequenceEqual("GIF89a"u8)))
            {
                ValidateStaticGif(data, header[10]);
                format = "GIF";
            }
            else
            {
                return Ps2TexResult.Fail("Not a PNG, BMP, or static GIF image.");
            }

            data.Position = 0;
            var fits = ImageFrameDecoder.Fits(data, MaximumPixels, int.MaxValue, cancellationToken);
            observed.ThrowIfSourceFailed();
            cancellationToken.ThrowIfCancellationRequested();
            if (!fits)
            {
                return Ps2TexResult.Fail("Image dimensions exceed the 16 megapixel limit.");
            }

            data.Position = 0;
            var image = ImageFrameDecoder.DecodeFirstFrame(data, format, validateCompleteImage: false,
                skipMetadata: true, cancellationToken);
            observed.ThrowIfSourceFailed();
            var pixels = MemoryMarshal.TryGetArray(image.Pixels, out var buffer)
                         && buffer.Offset == 0 && buffer.Array is { } owned && buffer.Count == owned.Length
                ? owned
                : image.Pixels.ToArray();
            if (format == "GIF")
            {
                ClearGifTransparentColors(pixels, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new Ps2TexResult([new Ps2Texture(0, image.Width, image.Height, 0, 0, pixels, format)]);
        }
        catch (Exception ex) when (ex is InvalidImageContentException or UnknownImageFormatException or
                                       InvalidDataException or EndOfStreamException or NotSupportedException or ArgumentException
                                       or OverflowException)
        {
            observed.ThrowIfSourceFailed(ex);
            return Ps2TexResult.Fail($"Invalid standard image: {ex.Message}");
        }
    }

    /// <summary>Preserves the legacy GIF convention of zero RGB beneath fully transparent pixels.</summary>
    /// <param name="pixels">The independently owned decoded GIF pixels in RGBA order, modified in place.</param>
    /// <param name="cancellationToken">Checked before each block of at most 16,384 pixels.</param>
    private static void ClearGifTransparentColors(Span<byte> pixels, CancellationToken cancellationToken)
    {
        const int blockBytes = 64 * 1024;
        for (var start = 0; start < pixels.Length; start += blockBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = pixels.Slice(start, Math.Min(blockBytes, pixels.Length - start));
            for (var offset = 0; offset < block.Length; offset += 4)
            {
                if (block[offset + 3] == 0)
                {
                    block[offset] = 0;
                    block[offset + 1] = 0;
                    block[offset + 2] = 0;
                }
            }
        }
    }

    /// <summary>Decodes an actual borrowed input, using Shared's bounded disk capture only when seeking is unavailable.</summary>
    /// <param name="input">The original readable cursor, never closed by this operation.</param>
    /// <param name="cancellationToken">Cancels capture, validation, decoding and result publication.</param>
    /// <returns>The existing RGBA result, or a per-image format/policy diagnostic including genuine encoded-size overflow.</returns>
    /// <remarks>Seekable input retains its incoming position. Forward-only input advances through at most the
    /// encoded limit plus one overflow byte. No encoded payload is retained in heap storage by this adapter.
    /// Original source failures and retained snapshot cleanup failures propagate instead of becoming size diagnostics.</remarks>
    public static Ps2TexResult ParseInput(Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (input.CanSeek)
        {
            return Parse(input, cancellationToken);
        }

        using var observed = new SourceReadObservationStream(input);
        SeekableInputSnapshot snapshot;
        try { snapshot = SeekableInputSnapshot.Create(observed, MaximumEncodedBytes, cancellationToken); }
        catch (NotSupportedException error)
        {
            observed.ThrowIfSourceFailed(error);
            // Failed temporary retirement carries a real owner and must not be hidden as an invalid image.
            if (error.Data.Contains("SeekableInputSnapshot.InputRetirement"))
            {
                throw;
            }
            return Ps2TexResult.Fail("Image exceeds the 64 MiB encoded-size limit.");
        }
        using (snapshot)
        {
            return Parse(snapshot.Stream, cancellationToken);
        }
    }

    /// <summary>Validates one complete static GIF without retaining its sub-block payloads.</summary>
    /// <param name="data">The existing cancellable, bounded borrowed image view.</param>
    /// <param name="globalPacked">The original logical-screen packed field.</param>
    private static void ValidateStaticGif(Stream data, byte globalPacked)
    {
        // Walk the complete GIF block stream before the one-frame decoder, so
        // its MaxFrames limit cannot silently turn an animation into a still.
        data.Position = 13;
        if ((globalPacked & 0x80) != 0)
        {
            RequireGifBytes(data, 3 * (2 << (globalPacked & 7)));
            data.Position += 3 * (2 << (globalPacked & 7));
        }

        var images = 0;
        Span<byte> control = stackalloc byte[6];
        Span<byte> descriptor = stackalloc byte[9];
        while (data.Position < data.Length)
        {
            switch (data.ReadByte())
            {
                case 0x3B:
                    if (data.Position != data.Length || images != 1)
                    {
                        throw new InvalidDataException("GIF must contain one image and end at its trailer.");
                    }

                    return;
                case 0x21:
                    RequireGifBytes(data, 1);
                    var label = data.ReadByte();
                    if (label == 0xF9)
                    {
                        RequireGifBytes(data, control.Length);
                        data.ReadExactly(control);
                        if (control[0] != 4 || control[5] != 0 || (control[1] & 2) != 0)
                        {
                            throw new InvalidDataException("GIF graphic control is invalid or requires user input.");
                        }
                    }
                    else if (label is 0xFE or 0xFF)
                    {
                        SkipGifSubBlocks(data);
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

                    RequireGifBytes(data, descriptor.Length);
                    data.ReadExactly(descriptor);
                    var packed = descriptor[8];
                    if ((packed & 0x80) != 0)
                    {
                        RequireGifBytes(data, 3 * (2 << (packed & 7)));
                        data.Position += 3 * (2 << (packed & 7));
                    }

                    RequireGifBytes(data, 1);
                    if (data.ReadByte() is < 2 or > 8)
                    {
                        throw new InvalidDataException("GIF LZW code size is invalid.");
                    }

                    SkipGifSubBlocks(data);
                    break;
                default:
                    throw new InvalidDataException("GIF contains an invalid block.");
            }
        }

        throw new InvalidDataException("GIF is missing its complete trailer.");
    }

    /// <summary>Skips only bounded GIF sub-block extents through their required terminator.</summary>
    /// <param name="data">The original cancellable image view at a sub-block length byte.</param>
    private static void SkipGifSubBlocks(Stream data)
    {
        while (true)
        {
            RequireGifBytes(data, 1);
            var length = data.ReadByte();
            if (length == 0)
            {
                return;
            }

            RequireGifBytes(data, length);
            data.Position += length;
        }
    }

    /// <summary>Rejects a GIF read or skip beyond the admitted encoded extent.</summary>
    /// <param name="data">The existing fixed-extent image view.</param>
    /// <param name="count">The nonnegative upcoming block size.</param>
    private static void RequireGifBytes(Stream data, int count)
    {
        if (data.Position < 0 || data.Position > data.Length - count)
        {
            throw new InvalidDataException("GIF block exceeds the file bounds.");
        }
    }

    /// <summary>Validates the complete PNG chunk stream and CRCs using a fixed 64 KiB scratch buffer.</summary>
    /// <param name="data">The original cancellable image view; animated PNG and trailing bytes stay rejected.</param>
    private static void ValidatePng(Stream data)
    {
        data.Position = 8;
        var hasImageData = false;
        var first = true;
        Span<byte> header = stackalloc byte[8];
        Span<byte> expectedCrc = stackalloc byte[4];
        var buffer = new byte[64 * 1024];
        var crc = new Crc32();
        while (data.Position <= data.Length - 12)
        {
            var position = data.Position;
            data.ReadExactly(header);
            var size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size > data.Length - position - 12)
            {
                throw new InvalidDataException("PNG chunk exceeds the file bounds.");
            }

            var length = (int)size;
            var type = header[4..];
            if (first && (!type.SequenceEqual("IHDR"u8) || length != 13))
            {
                throw new InvalidDataException("PNG is missing its IHDR header.");
            }

            crc.Reset();
            crc.Append(type);
            var remaining = length;
            while (remaining > 0)
            {
                var count = Math.Min(remaining, buffer.Length);
                data.ReadExactly(buffer.AsSpan(0, count));
                crc.Append(buffer.AsSpan(0, count));
                remaining -= count;
            }
            data.ReadExactly(expectedCrc);
            if (crc.GetCurrentHashAsUInt32() != BinaryPrimitives.ReadUInt32BigEndian(expectedCrc))
            {
                throw new InvalidDataException("PNG chunk failed CRC validation.");
            }

            if (type.SequenceEqual("acTL"u8))
            {
                throw new InvalidDataException("Animated PNG requires an animation decoder.");
            }

            hasImageData |= type.SequenceEqual("IDAT"u8);
            if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || !hasImageData || data.Position != data.Length)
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
