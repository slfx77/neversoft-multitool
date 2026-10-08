using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Inspects bounded VID1 poster input without buffering the complete video.</summary>
/// <remarks>
/// Scans chunk extents and every frame tag for legacy variant classification and count validation.
/// Read parses only the first VIDD bitstream; Scan retains no compressed payloads for later sequential decoding.
/// The caller owns the stream and must prevent concurrent access or mutation throughout this operation.
/// </remarks>
internal static class Vid1PosterReader
{
    internal const int MaximumDimension = 2048;
    internal const int MaximumPixels = 1024 * 1024;
    internal const int MaximumFrameBytes = 16 * 1024 * 1024;

    /// <summary>Creates a one-frame document using the existing VIDH and VIDD parsers.</summary>
    /// <param name="source">Borrowed readable, seekable stream; scanning starts at zero and leaves it open.</param>
    /// <param name="sourceName">Original entry name used by legacy variant rules.</param>
    /// <param name="cancellationToken">Cancels between chunk reads and bounded data copies.</param>
    /// <returns>A document containing only the first presentation frame, with its original frame rate.</returns>
    /// <exception cref="ArgumentException">The stream cannot read or seek.</exception>
    /// <exception cref="InvalidDataException">Chunk extents, header fields, or the complete frame census are invalid.</exception>
    /// <exception cref="NotSupportedException">Dimensions or the first compressed frame exceed poster admission limits.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static Vid1VideoFile Read(Stream source, string? sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek) throw new ArgumentException("A readable, seekable VID1 stream is required.", nameof(source));
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var scan = ScanCore(source, sourceName, cancellationToken);
            var firstFrame = new byte[scan.FirstVideoChunk.Size];
            ReadAt(source, scan.FirstVideoChunk.Offset, firstFrame, cancellationToken);
            var file = Vid1VideoFile.CreatePosterFrame(scan.Header, firstFrame, scan.Variant);
            cancellationToken.ThrowIfCancellationRequested();
            return file;
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("VID1 poster input is truncated.", error);
        }
        catch (OverflowException error)
        {
            throw new InvalidDataException("VID1 poster header contains an out-of-range value.", error);
        }
    }

    /// <summary>Checks the complete chunk/tag census without retaining compressed payloads.</summary>
    /// <param name="source">Borrowed readable seekable input protected from mutation by its owner.</param>
    /// <param name="sourceName">Original filename for variant precedence.</param>
    /// <param name="cancellationToken">Cancels bounded source reads and census iterations.</param>
    /// <returns>Metadata and extents for a later bounded sequential decoder.</returns>
    /// <exception cref="InvalidDataException">The container is malformed or truncated.</exception>
    /// <exception cref="NotSupportedException">Coded dimensions or the first frame exceed admission limits.</exception>
    internal static Vid1PosterScan Scan(Stream source, string? sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek) throw new ArgumentException("A readable, seekable VID1 stream is required.", nameof(source));
        cancellationToken.ThrowIfCancellationRequested();
        try { return ScanCore(source, sourceName, cancellationToken); }
        catch (EndOfStreamException error) { throw new InvalidDataException("VID1 poster input is truncated.", error); }
        catch (OverflowException error) { throw new InvalidDataException("VID1 poster header contains an out-of-range value.", error); }
    }

    /// <summary>Checks allocation limits before allocating compressed payloads or decoder state.</summary>
    /// <param name="width">Positive coded width.</param>
    /// <param name="height">Positive coded height.</param>
    /// <exception cref="NotSupportedException">The image exceeds the bounded poster profile.</exception>
    internal static void AdmitDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaximumDimension || height > MaximumDimension ||
            (long)width * height > MaximumPixels)
            throw new NotSupportedException("VID1 dimensions exceed the bounded poster profile.");
    }

    /// <summary>Scans one stable source extent and retains metadata without compressed frames.</summary>
    /// <param name="source">Borrowed seekable input.</param>
    /// <param name="sourceName">Original filename for variant precedence.</param>
    /// <param name="token">Cancellation checked by every read and frame iteration.</param>
    /// <returns>Validated metadata and source extents for bounded frame reads.</returns>
    private static Vid1PosterScan ScanCore(Stream source, string? sourceName, CancellationToken token)
    {
        var length = source.Length;
        var root = ReadChunk(source, 0, length, token);
        if (root.Tag != "VID1") throw new InvalidDataException("VID1 root chunk is missing.");
        var head = ReadChunk(source, root.End, length, token);
        if (head.Tag != "HEAD" || head.Size < 12) throw new InvalidDataException("VID1 HEAD chunk is missing or truncated.");
        var header = ReadHeader(source, head, token);
        AdmitDimensions(header.Width, header.Height);
        var classifier = new Vid1VariantClassifier(sourceName);
        Vid1PosterChunk? firstFrame = null;
        var count = 0L;
        var offset = head.End;
        while (length - offset >= 8)
        {
            token.ThrowIfCancellationRequested();
            if (StartsZeroPadding(source, offset, length, token)) break;
            var frame = ReadChunk(source, offset, length, token);
            if (frame.Tag != "FRAM") break; // Preserve the full reader's ignored non-FRAM trailer.
            var childOffset = frame.Offset + 0x20;
            while (frame.End - childOffset >= 8)
            {
                var child = ReadChunk(source, childOffset, frame.End, token);
                childOffset = child.End;
                if (child.Tag != "VIDD") continue;
                if (child.Size < 16) throw new InvalidDataException("VIDD payload is too small.");
                if (firstFrame is null && child.Size > MaximumFrameBytes)
                    throw new NotSupportedException("VID1 first compressed frame exceeds the poster limit.");
                var prefix = new byte[8];
                ReadAt(source, child.Offset + 8, prefix, token);
                classifier.Add(BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(6)));
                if (++count > header.FrameCount) throw new InvalidDataException("VID1 frame count does not match its header.");
                if (firstFrame is not null) continue;
                firstFrame = child;
            }
            if (childOffset < frame.End && !IsZeroRange(source, childOffset, frame.End, token))
                throw new InvalidDataException("VID1 FRAM child header is truncated.");
            offset = frame.End;
        }
        if (firstFrame is null || count != header.FrameCount)
            throw new InvalidDataException("VID1 frame count does not match its header.");
        token.ThrowIfCancellationRequested();
        return new Vid1PosterScan(header, classifier.Variant, head.End, length, firstFrame.Value);
    }

    /// <summary>Finds the first VIDH and passes its fixed prefix through the existing header parser.</summary>
    /// <param name="source">Borrowed seekable input.</param>
    /// <param name="head">Validated HEAD extent.</param>
    /// <param name="token">Cancellation for each header read.</param>
    /// <returns>The original validated dimensions, count and frame rate.</returns>
    private static Vid1VideoHeader ReadHeader(Stream source, Vid1PosterChunk head, CancellationToken token)
    {
        for (var offset = head.Offset + 12; head.End - offset >= 8;)
        {
            if (StartsZeroPadding(source, offset, head.End, token)) break;
            var child = ReadChunk(source, offset, head.End, token);
            if (child.Tag == "VIDH")
            {
                if (child.Size < 0x20) throw new InvalidDataException("VIDH chunk is too small.");
                var prefix = new byte[0x20];
                ReadAt(source, child.Offset, prefix, token);
                return Vid1VideoFile.ReadPosterHeader(prefix);
            }
            offset = child.End;
        }
        throw new InvalidDataException("VID1 chunk VIDH not found.");
    }

    /// <summary>Validates a chunk extent before seeking over or allocating any of its payload.</summary>
    /// <param name="source">Borrowed seekable input.</param>
    /// <param name="offset">Absolute header offset.</param>
    /// <param name="limit">Exclusive parent extent.</param>
    /// <param name="token">Cancellation before reading.</param>
    /// <returns>The checked chunk descriptor.</returns>
    internal static Vid1PosterChunk ReadChunk(Stream source, long offset, long limit, CancellationToken token)
    {
        if (offset < 0 || offset > limit || limit - offset < 8) throw new InvalidDataException("VID1 chunk header is truncated.");
        Span<byte> bytes = stackalloc byte[8];
        ReadAt(source, offset, bytes, token);
        var size = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        if (size < 8 || size > int.MaxValue || size > limit - offset)
            throw new InvalidDataException("VID1 chunk extent is invalid.");
        return new Vid1PosterChunk(Encoding.ASCII.GetString(bytes[..4]), offset, (int)size);
    }

    /// <summary>Checks the rare padding case without repeatedly scanning the remaining video for ordinary frames.</summary>
    /// <param name="source">Borrowed input.</param>
    /// <param name="offset">Possible padding start with at least eight bytes remaining.</param>
    /// <param name="end">Exclusive parent extent.</param>
    /// <param name="token">Cancellation for reads.</param>
    /// <returns>True only when the complete remaining extent is zero.</returns>
    internal static bool StartsZeroPadding(Stream source, long offset, long end, CancellationToken token)
    {
        Span<byte> prefix = stackalloc byte[8];
        ReadAt(source, offset, prefix, token);
        foreach (var value in prefix) if (value != 0) return false;
        return IsZeroRange(source, offset + 8, end, token);
    }

    /// <summary>Checks padding in bounded blocks without retaining the source extent.</summary>
    /// <param name="source">Borrowed input.</param>
    /// <param name="offset">First byte to examine.</param>
    /// <param name="end">Exclusive extent.</param>
    /// <param name="token">Cancellation between blocks.</param>
    /// <returns>Whether all bytes in the extent are zero.</returns>
    internal static bool IsZeroRange(Stream source, long offset, long end, CancellationToken token)
    {
        Span<byte> buffer = stackalloc byte[4096];
        while (offset < end)
        {
            var block = buffer[..(int)Math.Min(buffer.Length, end - offset)];
            ReadAt(source, offset, block, token);
            foreach (var value in block) if (value != 0) return false;
            offset += block.Length;
        }
        return true;
    }

    /// <summary>Handles short synchronous reads and checks cancellation between at most 64 KiB requests.</summary>
    /// <param name="source">Borrowed input; operating-system read latency remains external.</param>
    /// <param name="offset">Absolute position to read.</param>
    /// <param name="destination">Caller-owned bounded destination.</param>
    /// <param name="token">Cancellation before each underlying read and after completion.</param>
    internal static void ReadAt(Stream source, long offset, Span<byte> destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        source.Position = offset;
        while (!destination.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var read = source.Read(destination[..Math.Min(destination.Length, 64 * 1024)]);
            if (read == 0) throw new EndOfStreamException();
            destination = destination[read..];
        }
        token.ThrowIfCancellationRequested();
    }
}
