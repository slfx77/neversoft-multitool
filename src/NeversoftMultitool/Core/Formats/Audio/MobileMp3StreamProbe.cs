// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Inspects complete mobile MPEG carriers with the existing strict parser and exact recovery rules.</summary>
/// <remarks>Input is borrowed, readable, seekable and zero-based. The full declared extent is inspected regardless
/// of its initial position. Encoded frame interiors remain uninterpreted; no codec fidelity is established.</remarks>
internal static class MobileMp3StreamProbe
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private const int MaximumPaddingBytes = 4096;

    /// <summary>Reads bounded MPEG metadata and restores the borrowed cursor after an ordinary result.</summary>
    /// <param name="input">The complete zero-based carrier, including any original leading fragment and zero tail.</param>
    /// <param name="cancellationToken">Cancels each bounded read, candidate and frame inspection.</param>
    /// <returns>Exact mobile metadata and recovered byte range, or null for malformed or oversized input.</returns>
    /// <exception cref="ArgumentNullException">The input is null.</exception>
    /// <exception cref="ArgumentException">The input is not readable and seekable.</exception>
    /// <exception cref="IOException">The borrowed input fails to report its extent or position, seek or read.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Restoration follows valid and malformed results; a failing or canceled input retains its failure
    /// without another restoration attempt that could replace it. A final-byte check refuses a truncated declared
    /// extent without reading frame interiors or seeking beyond that extent. Forward-only owners must first use
    /// their existing bounded seekable preparation; this helper never owns, snapshots or disposes the source.</remarks>
    internal static MobileAudioFormatSupport.Info? Read(Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new LatePlatformAudioReader(input, cancellationToken);
        var originalPosition = input.Position;
        var result = reader.Length is < 4 or > MaximumBytes
            ? null : ReadCore(input, reader, (int)reader.Length, cancellationToken);
        input.Position = originalPosition;
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Retains strict full-stream admission before the original first-frame-limited recovery search.</summary>
    /// <param name="input">The same borrowed stream used by the strict MPEG parser.</param>
    /// <param name="reader">The bounded cursor over the original complete carrier.</param>
    /// <param name="length">The admitted mobile extent, no larger than sixty-four MiB.</param>
    /// <param name="cancellationToken">Cancels every candidate and strict frame walk.</param>
    /// <returns>The exact original mobile admission and recovery fields, or null.</returns>
    private static MobileAudioFormatSupport.Info? ReadCore(Stream input, LatePlatformAudioReader reader, int length,
        CancellationToken cancellationToken)
    {
        Span<byte> endpoint = stackalloc byte[1];
        if (!reader.TryRead(length - 1, endpoint))
        {
            return null;
        }
        if (LatePlatformAudio.ProbeMpegLayer3(input, 0, length, cancellationToken) is { } complete)
        {
            return CreateInfo(complete, 0, length, 0);
        }

        Span<byte> firstHeader = stackalloc byte[4];
        if (!reader.TryRead(0, firstHeader))
        {
            return null;
        }
        var firstLength = MobileAudioFormatSupport.MpegFrameLength(firstHeader, leadingFragment: true);
        if (firstLength == 0 || firstLength > length)
        {
            return null;
        }
        return ReadRecovery(input, reader, firstHeader, firstLength, length, cancellationToken);
    }

    /// <summary>Searches only inside the first declared frame and retains the exact original zero-tail admission.</summary>
    /// <param name="input">The same borrowed stream used for the final strict recheck.</param>
    /// <param name="reader">The complete original carrier's bounded cursor.</param>
    /// <param name="firstHeader">The original first four bytes, retaining their first-three-byte signature.</param>
    /// <param name="firstLength">The original leading header's declared frame length.</param>
    /// <param name="length">The exact complete carrier length within the existing mobile limit.</param>
    /// <param name="cancellationToken">Cancels every candidate, bounded read and strict frame walk.</param>
    /// <returns>The original recovered MPEG range and padding metadata, or null.</returns>
    private static MobileAudioFormatSupport.Info? ReadRecovery(Stream input, LatePlatformAudioReader reader,
        ReadOnlySpan<byte> firstHeader, int firstLength, int length, CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[4];
        Span<byte> paddingBytes = stackalloc byte[MaximumPaddingBytes];
        for (var start = 0; start < Math.Min(firstLength, length - 2); start++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (start > 0 && (!reader.TryRead(start, header[..3]) ||
                !header[..3].SequenceEqual(firstHeader[..3])))
            {
                continue;
            }

            var end = FindFrameEnd(reader, start, length);
            var padding = length - end;
            if (padding is < 1 or > MaximumPaddingBytes ||
                !reader.TryRead(end, paddingBytes[..padding]) ||
                paddingBytes[..padding].IndexOfAnyExcept((byte)0) >= 0)
            {
                continue;
            }
            if (LatePlatformAudio.ProbeMpegLayer3(input, start, end - start, cancellationToken) is { } stream)
            {
                return CreateInfo(stream, start, end - start, padding);
            }
        }
        return null;
    }

    /// <summary>Walks only complete declared frames using the byte parser's existing framing cursor.</summary>
    /// <param name="reader">The original bounded metadata cursor, checking its cancellation token on each read.</param>
    /// <param name="start">The exact candidate start inside the original first frame.</param>
    /// <param name="length">The full original carrier extent, never exceeded by a read.</param>
    /// <returns>The first invalid or incomplete frame's offset, or the complete carrier endpoint.</returns>
    private static int FindFrameEnd(LatePlatformAudioReader reader, int start, int length)
    {
        Span<byte> header = stackalloc byte[4];
        var end = start;
        while (end < length)
        {
            var size = length - end >= header.Length && reader.TryRead(end, header)
                ? MobileAudioFormatSupport.MpegFrameLength(header) : 0;
            if (size == 0 || size > length - end)
            {
                break;
            }
            end += size;
        }
        return end;
    }

    /// <summary>Preserves the byte parser's exact format, timeline and recovered carrier range.</summary>
    /// <param name="stream">The unchanged strict MPEG parser result.</param>
    /// <param name="offset">The number of omitted original leading bytes.</param>
    /// <param name="length">The complete MPEG payload length passed to the decoder.</param>
    /// <param name="padding">The number of omitted original trailing zero bytes.</param>
    /// <returns>The existing mobile metadata shape without normalization or approximation.</returns>
    private static MobileAudioFormatSupport.Info CreateInfo(LatePlatformAudioProbeResult stream, int offset,
        int length, int padding)
        => new("MP3", stream.SampleRate!.Value, stream.Channels!.Value, stream.TimelineSampleCount!.Value,
            offset, length, padding);
}
