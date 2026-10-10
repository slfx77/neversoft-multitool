using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Texture.Pvr;

/// <summary>
///     Decodes standalone PVR texture files (GBIX+PVRT container format) to PNG.
///     Bridges the standard Sega Dreamcast PVR container to the existing PvrTextureDecoder.
/// </summary>
public static class PvrFileDecoder
{
    private static readonly byte[] GbixMagic = "GBIX"u8.ToArray();
    private static readonly byte[] PvrtMagic = "PVRT"u8.ToArray();

    /// <summary>
    ///     Decodes a PVR texture to RGBA pixel data for preview.
    /// </summary>
    public static (byte[] Rgba, int Width, int Height)? DecodeToRgba(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var reader = new BinaryReader(stream);
        return DecodeToRgba(reader, 0);
    }

    /// <summary>In-memory variant of <see cref="DecodeToRgba(string)" />.</summary>
    public static (byte[] Rgba, int Width, int Height)? DecodeToRgba(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        return DecodeToRgba(reader, 0);
    }

    /// <summary>
    ///     Decodes a PVR texture from a stream to RGBA pixel data.
    ///     The reader should be positioned at the start of the GBIX or PVRT header.
    /// </summary>
    public static (byte[] Rgba, int Width, int Height)? DecodeToRgba(BinaryReader reader, long pvrDataOffset)
    {
        var header = ParseHeader(reader, pvrDataOffset);
        if (header == null)
        {
            return null;
        }

        var textureBuffer = PvrTextureDecoder.Extract16BitTexture(reader, header);
        if (textureBuffer == null)
        {
            return null;
        }

        var rgbaPixels = ColorHelpers.Convert16BitTextureToRgba(
            header.PixelFormat, header.Width, header.Height, textureBuffer);
        return (rgbaPixels, header.Width, header.Height);
    }

    /// <summary>Returns the unchanged base preview plus complete authored standalone PVR mip levels when available.</summary>
    /// <param name="data">Borrowed complete GBIX/PVRT bytes; the input array is never modified or retained.</param>
    /// <param name="cancellationToken">Cancels before decoding, between decoder stages and before returning images.</param>
    /// <returns>Producer-owned RGBA images largest-first, or the original null result when the base cannot decode.</returns>
    /// <exception cref="OperationCanceledException">The original preview request is canceled.</exception>
    /// <exception cref="EndOfStreamException">The existing base decoder encounters truncated encoded pixels.</exception>
    /// <remarks>
    ///     Only existing square power-of-two twiddled/VQ mip layouts expose additional levels. Other layouts and
    ///     incomplete declared mip extents retain the exact base-only path. VQ stops at its authored 2x2 level;
    ///     no levels are synthesized. Existing base PNG, thumbnail and public decoder APIs are unchanged.
    ///     Existing decoder calls remain synchronous; cancellation is observed at their boundaries. Decoded arrays
    ///     use O(width*height) memory, including the original base and the existing full-chain decoder workspace.
    /// </remarks>
    internal static IReadOnlyList<DecodedImage>? DecodePreviewImages(byte[] data,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        var decoded = DecodeToRgba(reader, 0);
        cancellationToken.ThrowIfCancellationRequested();
        if (decoded is not { } surface)
        {
            return null;
        }

        var baseImage = new DecodedImage(surface.Width, surface.Height, surface.Rgba);
        // Reuse the same header parser after the unchanged base decoder; do not duplicate container grammar.
        var header = ParseHeader(reader, 0);
        if (header is null || !HasCompletePreviewMipChain(header))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [baseImage];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var chain = PvrTextureDecoder.Extract16BitTextureWithMips(reader, header);
        cancellationToken.ThrowIfCancellationRequested();
        if (chain is null || chain.MipCount <= 1)
        {
            return [baseImage];
        }

        var images = new DecodedImage[chain.MipCount];
        images[0] = baseImage;
        for (var level = 1; level < images.Length; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dimension = header.Width >> level;
            var pixels = ColorHelpers.Convert16BitTextureToRgba(header.PixelFormat, dimension, dimension,
                chain.Levels[level]);
            images[level] = new DecodedImage(dimension, dimension, pixels);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return images;
    }

    /// <summary>Limits optional level exposure to the existing full-chain decoder's complete square layouts.</summary>
    /// <param name="header">The already parsed PVRT metadata and declared encoded extent.</param>
    /// <returns>Whether every existing decoder level fits within the declared PVRT payload.</returns>
    /// <remarks>This only admits optional preview levels; it never rejects or changes the original base surface.</remarks>
    private static bool HasCompletePreviewMipChain(PsxTextureHeader header)
    {
        var format = header.PixelFormat & 0xFF00;
        if (format is not (0x200 or 0x400) || header.Width != header.Height
            || header.Width < 2 || (header.Width & (header.Width - 1)) != 0)
        {
            return false;
        }

        var vq = format == 0x400;
        long required = vq ? 0x801 : 2; // Existing codebook/sentinel or 16-bit sentinel.
        for (var dimension = vq ? 2 : 1; dimension <= header.Width; dimension *= 2)
        {
            required += vq ? (long)(dimension / 2) * (dimension / 2) : (long)dimension * dimension * 2;
        }
        return required <= header.Size;
    }

    /// <summary>
    ///     Decodes PVR bytes and writes the result to a PNG file. Used by archive-sourced
    ///     PVR entries where no filesystem path exists.
    /// </summary>
    public static bool DecodeToPng(byte[] data, string pngPath)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        return DecodeToPng(reader, 0, pngPath);
    }

    /// <summary>
    ///     Decodes a PVR texture from a stream and writes it as a PNG file.
    ///     The reader should be positioned at the start of the GBIX or PVRT header.
    /// </summary>
    public static bool DecodeToPng(BinaryReader reader, long pvrDataOffset, string pngPath)
    {
        var header = ParseHeader(reader, pvrDataOffset);
        if (header == null)
        {
            return false;
        }

        var textureBuffer = PvrTextureDecoder.Extract16BitTexture(reader, header);
        if (textureBuffer == null)
        {
            return false;
        }

        var rgbaPixels = ColorHelpers.Convert16BitTextureToRgba(
            header.PixelFormat, header.Width, header.Height, textureBuffer);
        ImageWriter.WritePng(pngPath, header.Width, header.Height, rgbaPixels);

        return true;
    }

    private static PsxTextureHeader? ParseHeader(BinaryReader reader, long pvrDataOffset)
    {
        reader.BaseStream.Seek(pvrDataOffset, SeekOrigin.Begin);

        // Check for GBIX header (optional — some PVR files start directly with PVRT)
        var magic = reader.ReadBytes(4);
        if (magic.AsSpan().SequenceEqual(GbixMagic))
        {
            var gbixDataSize = reader.ReadUInt32();
            reader.BaseStream.Seek(gbixDataSize, SeekOrigin.Current);
            magic = reader.ReadBytes(4);
        }

        // Validate PVRT magic
        if (!magic.AsSpan().SequenceEqual(PvrtMagic))
        {
            return null;
        }

        // Parse PVRT header
        var pvrtDataSize = reader.ReadUInt32();
        if (pvrtDataSize < 8 ||
            pvrtDataSize > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            return null;
        }

        var pixelFormat = reader.ReadByte();
        var dataType = reader.ReadByte();
        reader.ReadUInt16(); // padding
        var width = reader.ReadUInt16();
        var height = reader.ReadUInt16();

        // Pixel data starts here
        var textureDataOffset = reader.BaseStream.Position;
        var textureDataSize = pvrtDataSize - 8; // subtract the 8 metadata bytes

        return new PsxTextureHeader
        {
            PalSize = 65536,
            PixelFormat = (uint)(dataType << 8) | pixelFormat,
            Width = width,
            Height = height,
            Size = textureDataSize,
            TextureOffset = textureDataOffset
        };
    }
}
