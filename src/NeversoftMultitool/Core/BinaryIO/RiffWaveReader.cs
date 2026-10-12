using System.Buffers.Binary;

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     Minimal RIFF/WAVE chunk walker, written against the real Neversoft corpus
///     rather than the spec, because the shipped files break the spec in two ways
///     that a naive reader trips over:
///     <list type="bullet">
///         <item>
///             The RIFF size field is unreliable — all 788 THUG2 PC <c>.snd</c>
///             declare roughly 4x the actual file length, and 2,660 of 2,752
///             <c>.pcm</c> are off by 2. The walk is bounded by the real buffer.
///         </item>
///         <item>
///             Around 130 <c>.snd</c> carry corrupt trailing chunks (ids like
///             <c>mpl&lt;</c>, <c>extZ</c>) from their authoring tool, so the walk
///             STOPS at <c>data</c> and never continues past it.
///         </item>
///     </list>
///     Payload offsets reach 1,028 bytes in the combined THUG2 audio corpus
///     (an Xbox <c>.pcm</c> with a <c>bext</c>-prefixed broadcast-WAV layout;
///     PC <c>.snd</c> reaches 1,024), so a header prefix read must be generous.
/// </summary>
public static class RiffWaveReader
{
    /// <summary>Bytes to read when probing a file: the largest observed PCM/SND data offset is 1,028.</summary>
    public const int HeaderProbeBytes = 8192;

    public static bool IsRiffWave(ReadOnlySpan<byte> data)
    {
        return data.Length >= 12
               && data[..4].SequenceEqual("RIFF"u8)
               && data.Slice(8, 4).SequenceEqual("WAVE"u8);
    }

    public static bool TryRead(ReadOnlySpan<byte> data, out RiffWaveInfo info)
    {
        info = default;
        if (!IsRiffWave(data))
        {
            return false;
        }

        var haveFormat = false;
        var format = default(RiffWaveInfo);

        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var id = data.Slice(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            var payload = offset + 8;

            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || payload + 16 > data.Length)
                {
                    return false;
                }

                var formatBytes = size >= 20 && payload + 20 <= data.Length ? 20 : 16;
                format = ReadFormat(data.Slice(payload, formatBytes), format.SamplesPerBlock);
                haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!haveFormat)
                {
                    return false;
                }

                // Clamp: the declared size is not trustworthy (see class remarks).
                var available = data.Length - payload;
                var length = size > (uint)available ? available : (int)size;
                info = format with { DataOffset = payload, DataLength = length };
                return true;
            }

            // Advance with the RIFF word-pad, guarding against a bogus size that
            // would overflow or walk backwards.
            var advance = 8L + size + (size & 1);
            if (advance <= 0 || offset + advance > data.Length)
            {
                return false;
            }

            offset += (int)advance;
        }

        return false;
    }

    /// <summary>Walks the same RIFF chunks over a borrowed complete input without materializing its payload.</summary>
    /// <param name="input">Borrowed readable input; seekable inputs use a zero-based complete extent, otherwise reading begins at the current cursor.</param>
    /// <param name="info">The same format fields and actual-extent-clamped data range as the span overload.</param>
    /// <param name="cancellationToken">Checked before and after each bounded read and chunk movement.</param>
    /// <returns>True after the first data chunk preceded by a readable format; false for malformed chunk layout.</returns>
    /// <exception cref="ArgumentNullException">The borrowed input is null.</exception>
    /// <exception cref="ArgumentException">The input is not readable.</exception>
    /// <exception cref="IOException">The input cannot be read or its complete extent exceeds the existing int representation.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Ignores the declared RIFF size and stops at data, preserving word padding and optional format-extension rules.
    /// The input is neither disposed nor copied. Seekable inputs skip audio data; forward-only inputs verify the
    /// declared data extent or actual EOF using a bounded discard buffer without querying Length or Position.</remarks>
    internal static bool TryRead(Stream input, out RiffWaveInfo info, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead)
        {
            throw new ArgumentException("RIFF input must be readable.", nameof(input));
        }
        if (!input.CanSeek)
        {
            return TryReadForward(input, out info, cancellationToken);
        }

        var extent = input.Length;
        if (extent > int.MaxValue)
        {
            throw new IOException("The audio input exceeds the original int byte-array representation limit.");
        }

        info = default;
        if (extent < 12)
        {
            return false;
        }
        Span<byte> header = stackalloc byte[20];
        ReadHeader(input, 0, header[..12], cancellationToken);
        if (!IsRiffWave(header[..12]))
        {
            return false;
        }

        var length = (int)extent;
        var offset = 12;
        var haveFormat = false;
        var format = default(RiffWaveInfo);
        while ((long)offset + 8 <= length)
        {
            ReadHeader(input, offset, header[..8], cancellationToken);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            var payload = offset + 8;
            if (header[..4].SequenceEqual("fmt "u8))
            {
                if (size < 16 || (long)payload + 16 > length)
                {
                    return false;
                }
                var formatBytes = size >= 20 && (long)payload + 20 <= length ? 20 : 16;
                ReadHeader(input, payload, header[..formatBytes], cancellationToken);
                format = ReadFormat(header[..formatBytes], format.SamplesPerBlock);
                haveFormat = true;
            }
            else if (header[..4].SequenceEqual("data"u8))
            {
                if (!haveFormat)
                {
                    return false;
                }
                var available = length - payload;
                var dataLength = size > (uint)available ? available : (int)size;
                info = format with { DataOffset = payload, DataLength = dataLength };
                return true;
            }

            var advance = 8L + size + (size & 1);
            if (advance <= 0 || offset + advance > length)
            {
                return false;
            }
            offset += (int)advance;
        }

        return false;
    }

    /// <summary>Walks a forward-only RIFF input and verifies its first data extent without a seekable snapshot.</summary>
    /// <param name="input">The borrowed forward-only cursor at the beginning of the remaining input.</param>
    /// <param name="info">Format metadata whose data length is verified by bounded reads or actual EOF.</param>
    /// <param name="cancellationToken">Checked before and after every bounded source read.</param>
    /// <returns>True for the same readable fmt/data layout as the span parser, otherwise false.</returns>
    /// <exception cref="IOException">Source access fails or consumed offsets cannot fit the existing int representation.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static bool TryReadForward(Stream input, out RiffWaveInfo info, CancellationToken cancellationToken)
    {
        info = default;
        long consumed = 0;
        Span<byte> header = stackalloc byte[20];
        if (ReadForwardPrefix(input, header[..12], ref consumed, cancellationToken) < 12 ||
            !IsRiffWave(header[..12]))
        {
            return false;
        }

        var discard = new byte[64 * 1024];
        var haveFormat = false;
        var format = default(RiffWaveInfo);
        while (ReadForwardPrefix(input, header[..8], ref consumed, cancellationToken) == 8)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            var payload = (int)consumed;
            var prefixBytes = 0;
            if (header[..4].SequenceEqual("fmt "u8))
            {
                if (size < 16)
                {
                    return false;
                }
                var wanted = size >= 20 ? 20 : 16;
                prefixBytes = ReadForwardPrefix(input, header[..wanted], ref consumed, cancellationToken);
                if (prefixBytes < 16)
                {
                    return false;
                }
                format = ReadFormat(header[..(prefixBytes >= 20 ? 20 : 16)], format.SamplesPerBlock);
                haveFormat = true;
            }
            else if (header[..4].SequenceEqual("data"u8))
            {
                if (!haveFormat)
                {
                    return false;
                }
                var length = DiscardForward(input, size, discard, ref consumed, cancellationToken);
                info = format with { DataOffset = payload, DataLength = (int)length };
                return true;
            }

            var remaining = (long)size + (size & 1) - prefixBytes;
            if (DiscardForward(input, remaining, discard, ref consumed, cancellationToken) < remaining)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Completes one bounded forward read or returns its actual prefix at EOF, tracking representable offsets.</summary>
    /// <param name="input">The borrowed readable cursor, without length or position queries.</param>
    /// <param name="destination">The bounded header or discard window to fill.</param>
    /// <param name="consumed">Actual bytes consumed since this operation began.</param>
    /// <param name="cancellationToken">Checked around each source read, including short reads and EOF.</param>
    /// <returns>The actual bytes placed in the destination.</returns>
    /// <exception cref="IOException">Reading fails or the consumed input exceeds the existing int byte-array representation.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static int ReadForwardPrefix(Stream input, Span<byte> destination, ref long consumed,
        CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(destination.Length - filled, int.MaxValue - consumed + 1);
            var read = input.Read(destination.Slice(filled, count));
            cancellationToken.ThrowIfCancellationRequested();
            consumed += read;
            if (consumed > int.MaxValue)
            {
                throw new IOException("The audio input exceeds the original int byte-array representation limit.");
            }
            if (read == 0)
            {
                break;
            }
            filled += read;
        }
        return filled;
    }

    /// <summary>Discards only the requested forward extent, stopping at verified completion or actual EOF.</summary>
    /// <param name="input">The borrowed original cursor.</param>
    /// <param name="bytes">The declared chunk remainder or data extent.</param>
    /// <param name="buffer">The single reusable bounded read buffer.</param>
    /// <param name="consumed">Actual bytes consumed from the current occurrence.</param>
    /// <param name="cancellationToken">Checked at every underlying read.</param>
    /// <returns>The actual discarded byte count, never an inferred declared duration.</returns>
    /// <exception cref="IOException">Source access or input representation fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static long DiscardForward(Stream input, long bytes, byte[] buffer, ref long consumed,
        CancellationToken cancellationToken)
    {
        long discarded = 0;
        while (discarded < bytes)
        {
            var count = (int)Math.Min(bytes - discarded, buffer.Length);
            var read = ReadForwardPrefix(input, buffer.AsSpan(0, count), ref consumed, cancellationToken);
            discarded += read;
            if (read < count)
            {
                break;
            }
        }
        return discarded;
    }

    /// <summary>Interprets the common format prefix, retaining an earlier extension when a later format lacks one.</summary>
    /// <param name="format">Exactly the available sixteen- or twenty-byte format prefix.</param>
    /// <param name="previousSamplesPerBlock">The existing walker's prior extension value.</param>
    /// <returns>Identical format fields for the span and stream chunk walkers.</returns>
    private static RiffWaveInfo ReadFormat(ReadOnlySpan<byte> format, int previousSamplesPerBlock)
    {
        var samplesPerBlock = format.Length >= 20 && BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(16, 2)) >= 2
            ? BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(18, 2))
            : previousSamplesPerBlock;
        return new RiffWaveInfo(
            BinaryPrimitives.ReadUInt16LittleEndian(format[..2]),
            BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(2, 2)),
            (int)BinaryPrimitives.ReadUInt32LittleEndian(format.Slice(4, 4)),
            (int)BinaryPrimitives.ReadUInt32LittleEndian(format.Slice(8, 4)),
            BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(12, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(14, 2)),
            samplesPerBlock, 0, 0);
    }

    /// <summary>Reads one fixed-size header at an absolute input offset without owning the borrowed cursor.</summary>
    /// <param name="input">The readable, seekable operation input.</param>
    /// <param name="offset">The validated zero-based header offset.</param>
    /// <param name="header">The small destination prefix, never an input-sized allocation.</param>
    /// <param name="cancellationToken">The request token checked around the read.</param>
    /// <exception cref="IOException">Seeking or completing the header read fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void ReadHeader(Stream input, int offset, Span<byte> header, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = offset;
        input.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    ///     Reads a bounded prefix of a file and parses it. Enough for every
    ///     corpus layout; a file whose <c>data</c> chunk starts beyond
    ///     <see cref="HeaderProbeBytes" /> simply fails to probe.
    /// </summary>
    public static bool TryReadHeader(string path, out RiffWaveInfo info)
    {
        info = default;
        try
        {
            using var stream = File.OpenRead(path);
            var length = (int)Math.Min(HeaderProbeBytes, stream.Length);
            var buffer = new byte[length];
            stream.ReadExactly(buffer, 0, length);
            if (!TryRead(buffer, out info))
            {
                return false;
            }

            // TryRead clamps the data chunk to its input span. For a bounded
            // header probe, replace that prefix length with the same clamp
            // against the actual file while preserving the existing int API.
            var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(
                buffer.AsSpan(info.DataOffset - sizeof(uint), sizeof(uint)));
            var availableLength = Math.Max(0L, stream.Length - info.DataOffset);
            var dataLength = Math.Min(declaredLength, availableLength);
            info = info with { DataLength = (int)Math.Min(dataLength, int.MaxValue) };
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
