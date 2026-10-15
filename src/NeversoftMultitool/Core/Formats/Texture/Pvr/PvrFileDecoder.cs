using System.Runtime.ExceptionServices;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.IO;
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
    private static readonly IReadOnlyList<IReadOnlyList<string>> InputRetirementStages =
    [
        ["PvrFileDecoder.InputRetirement"],
        ["PvrFileDecoder.SnapshotRetirement", "SeekableInputSnapshot.InputRetirement",
            "PreEntrySnapshot.EncodedInputRetirement", "PreEntrySnapshot.DecodedInputRetirement"]
    ];
    private static readonly string[] PreparationFailures = [];

    /// <summary>Projects known failed PVR cursor and snapshot cleanup before the caller's original source lease.</summary>
    /// <param name="failure">The original completed failure graph, captured before presentation or cancellation normalization.</param>
    /// <returns>A cached retryable owner, or null when no known input remains pending.</returns>
    /// <remarks>Projection never releases an input. The caller keeps its source lease until this owner retires.</remarks>
    internal static IAsyncDisposable? GetInputRetirement(Exception failure) =>
        AssetInputRetirement.GetRetirement(failure, "PvrFileDecoder.Retirement", InputRetirementStages, PreparationFailures);

    /// <summary>Decodes the original asset occurrence without requiring its complete encoded byte array.</summary>
    /// <param name="source">Borrowed source or archive occurrence, retained by the caller through marked cleanup.</param>
    /// <param name="cancellationToken">Cancels opening, bounded source reads and completed-result publication.</param>
    /// <returns>The unchanged base RGBA image, or the decoder's existing null result.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Reading or owned-input retirement fails; marked cleanup remains retryable.</exception>
    internal static (byte[] Rgba, int Width, int Height)? DecodeToRgba(AssetSource source,
        CancellationToken cancellationToken = default) =>
        ReadSource(source, reader => DecodeToRgba(reader, 0), cancellationToken);

    /// <summary>Retires encoded input before publishing the unchanged PNG output.</summary>
    /// <param name="source">The original borrowed asset occurrence, never reopened by path.</param>
    /// <param name="pngPath">The existing output path and direct-overwrite policy.</param>
    /// <param name="cancellationToken">Cancels source preparation and decode before publication.</param>
    /// <returns>True after writing one decoded base image; false for the existing unavailable result.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled before PNG publication.</exception>
    /// <exception cref="IOException">Input cleanup or the existing output writer fails.</exception>
    internal static bool DecodeToPng(AssetSource source, string pngPath, CancellationToken cancellationToken = default)
    {
        var decoded = DecodeToRgba(source, cancellationToken);
        if (decoded is not { } image)
        {
            return false;
        }
        ImageWriter.WritePng(pngPath, image.Width, image.Height, image.Rgba);
        return true;
    }

    /// <summary>Opens one zero-based remaining range, snapshotting only when the original cursor cannot seek.</summary>
    /// <typeparam name="TResult">The existing decoder result, which owns its decoded arrays independently.</typeparam>
    /// <param name="source">The exact borrowed asset whose archive/source lease remains caller-owned.</param>
    /// <param name="decode">The existing synchronous decoder borrowing this method's reader until it returns.</param>
    /// <param name="cancellationToken">Cancels each range read/seek and forward-only snapshot boundary.</param>
    /// <returns>The decoder's result only after owned cursors and temporary storage have retired.</returns>
    /// <exception cref="OperationCanceledException">The original request cancels source access or decoding.</exception>
    /// <exception cref="IOException">Source access or cleanup fails; failed resources remain marked for explicit retry.</exception>
    /// <remarks>Preserves known archive entries' existing int-sized admission before opening. Seekable remaining
    /// extents and unknown-length forward capture retain the managed byte-array size boundary; no smaller cap is added.
    /// Forward-only capture uses bounded memory and temporary disk. Twiddle/VQ decoding still allocates decoded words,
    /// codebooks and RGBA levels; this is not whole-image streaming. No source owner is disposed.</remarks>
    private static TResult ReadSource<TResult>(AssetSource source, Func<BinaryReader, TResult> decode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }
        Stream? input = null;
        SeekableInputSnapshot? snapshot = null;
        BorrowedReadOnlyRangeStream? range = null;
        TResult result = default!;
        Exception? failure = null;
        try
        {
            input = source.OpenRead(cancellationToken);
            var readable = input;
            if (!input.CanSeek)
            {
                snapshot = SeekableInputSnapshot.Create(input, Array.MaxLength, cancellationToken);
                readable = snapshot.Stream;
            }
            var origin = readable.Position;
            var length = readable.Length - origin;
            if (length > Array.MaxLength)
            {
                throw new IOException("The PVR input exceeds the existing byte-array size limit.");
            }
            range = new BorrowedReadOnlyRangeStream(readable, origin, length, cancellationToken);
            using var reader = new BinaryReader(range, Encoding.UTF8, leaveOpen: true);
            result = decode(reader);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            failure = RetireInput(range, failure, "PvrFileDecoder.InputRetirement");
            failure = RetireInput(snapshot, failure, "PvrFileDecoder.SnapshotRetirement");
            failure = RetireInput(input, failure, "PvrFileDecoder.InputRetirement");
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Attempts one synchronous cursor or snapshot release without losing earlier input diagnostics.</summary>
    /// <param name="resource">One original resource, or null when preparation did not create it.</param>
    /// <param name="failure">The original operation failure, if any.</param>
    /// <param name="marker">The known ordered marker used by the caller's retained failure projector.</param>
    /// <returns>The original failure, or the first cleanup exception when processing succeeded.</returns>
    private static Exception? RetireInput(IDisposable? resource, Exception? failure, string marker)
    {
        if (resource is null)
        {
            return failure;
        }
        try
        {
            resource.Dispose();
        }
        catch (Exception cleanup)
        {
            var primary = failure ?? cleanup;
            if (!ReferenceEquals(primary, cleanup))
            {
                primary.Data[marker + ".CleanupFailure"] = cleanup;
            }
            if (primary.Data[marker] is List<IDisposable> pending)
            {
                pending.Add(resource);
            }
            else
            {
                primary.Data[marker] = new List<IDisposable> { resource };
            }
            return primary;
        }
        return failure;
    }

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

    /// <summary>Decodes the same base and authored mip surfaces through one original source cursor.</summary>
    /// <param name="source">The caller-retained source; seekable inputs borrow their remaining extent without a snapshot.</param>
    /// <param name="cancellationToken">Cancels opening, snapshot capture, decoder reads and result publication.</param>
    /// <returns>Largest-first original RGBA levels, or the existing unavailable result.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Reading or owned-input retirement fails with original failure identity preserved.</exception>
    internal static IReadOnlyList<DecodedImage>? DecodePreviewImages(AssetSource source,
        CancellationToken cancellationToken = default) =>
        ReadSource(source, reader => DecodePreviewImages(reader, 0, cancellationToken), cancellationToken);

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
        return DecodePreviewImages(reader, 0, cancellationToken);
    }

    /// <summary>Returns unchanged base and authored mip levels while leaving the caller's seekable reader open.</summary>
    /// <param name="reader">The borrowed readable, seekable cursor used exclusively through all decoder calls.</param>
    /// <param name="pvrDataOffset">Absolute offset of this GBIX/PVRT container within the borrowed cursor.</param>
    /// <param name="cancellationToken">Cancels between decoder stages and at token-bound source reads.</param>
    /// <returns>The existing largest-first levels without synthesizing missing mip images.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="EndOfStreamException">The unchanged base or mip decoder encounters truncated pixels.</exception>
    internal static IReadOnlyList<DecodedImage>? DecodePreviewImages(BinaryReader reader, long pvrDataOffset,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var decoded = DecodeToRgba(reader, pvrDataOffset);
        cancellationToken.ThrowIfCancellationRequested();
        if (decoded is not { } surface)
        {
            return null;
        }

        var baseImage = new DecodedImage(surface.Width, surface.Height, surface.Rgba);
        // Reuse the same header parser after the unchanged base decoder; do not duplicate container grammar.
        var header = ParseHeader(reader, pvrDataOffset);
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
