using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Parser for the two measured THPS4-PC audio-only Bink dialects. The
///     exact 4x4/15 fps/one-track layout prevents ordinary Bink movies from
///     being claimed; each caller adds the tighter rate/flag profile belonging
///     to its own file family.
/// </summary>
internal static class BinkAudioCarrier
{
    private const int FixedHeaderSize = 44;
    private const int TrackMetadataSize = 12;
    private const int FrameIndexOffset = FixedHeaderSize + TrackMetadataSize;
    private const int IndexBufferSize = 4096;

    /// <summary>Validates the original borrowed byte payload without copying it.</summary>
    /// <param name="data">The complete original carrier bytes.</param>
    /// <param name="profile">The exact DEE or SMO rate/flag profile.</param>
    /// <returns>Original authored metadata, or null when any framing/profile check fails.</returns>
    internal static BinkAudioCarrierInfo? Probe(ReadOnlySpan<byte> data, BinkAudioCarrierProfile profile)
    {
        var info = ProbeHeader(data, data.Length, profile, out var frameIndexEnd);
        if (info == null)
        {
            return null;
        }

        long previousOffset = -1;
        long maximumFrameSpan = 0;
        for (var index = 0L; index <= info.FrameCount; index++)
        {
            var indexPosition = FrameIndexOffset + index * sizeof(uint);
            var rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)indexPosition, sizeof(uint)));
            if (!AcceptIndexOffset(rawOffset, index, frameIndexEnd, data.Length, ref previousOffset, ref maximumFrameSpan))
            {
                return null;
            }
        }

        return IsCompleteIndex(info, data.Length, previousOffset, maximumFrameSpan) ? info : null;
    }

    /// <summary>Probes the remaining seekable carrier using fixed metadata buffers and restores its borrowed cursor.</summary>
    /// <param name="borrowedSource">Readable, seekable input retained and serialized by its caller.</param>
    /// <param name="profile">The exact DEE or SMO rate/flag profile.</param>
    /// <param name="cancellationToken">Cancels before and after bounded reads and before returning metadata.</param>
    /// <returns>Metadata, or null for malformed framing, physical EOF, changed extent or an extent above Array.MaxLength.</returns>
    /// <exception cref="ArgumentException">The source cannot read and seek.</exception>
    /// <exception cref="IOException">A source operation fails; explicit source exceptions propagate unchanged.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels the probe.</exception>
    /// <remarks>No payload or frame-index array is materialized. Payload bytes are skipped except for a final-byte
    /// existence read. The Array.MaxLength ceiling retains the practical former path-buffer admission. The source
    /// remains open; restoration failure alone propagates, or accompanies an existing primary exception in
    /// Data["BinkAudioCarrier.CursorRestoreFailure"].</remarks>
    internal static BinkAudioCarrierInfo? Probe(Stream borrowedSource, BinkAudioCarrierProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(borrowedSource);
        cancellationToken.ThrowIfCancellationRequested();
        if (!borrowedSource.CanRead || !borrowedSource.CanSeek)
        {
            throw new ArgumentException("A Bink metadata probe requires readable, seekable input.", nameof(borrowedSource));
        }

        var origin = borrowedSource.Position;
        Exception? failure = null;
        try
        {
            return ProbeStream(borrowedSource, origin, profile, cancellationToken);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                borrowedSource.Position = origin;
            }
            catch (Exception restoreFailure) when (failure is not null)
            {
                failure.Data["BinkAudioCarrier.CursorRestoreFailure"] = restoreFailure;
            }
        }
    }

    /// <summary>Reads only the header, all index words and the last carrier byte within the captured extent.</summary>
    /// <param name="source">The borrowed seekable cursor initially at origin.</param>
    /// <param name="origin">The first carrier byte within the source.</param>
    /// <param name="profile">The exact rate/flag profile.</param>
    /// <param name="cancellationToken">The original probe token.</param>
    /// <returns>The admitted metadata or null for malformed/truncated/changing input.</returns>
    private static BinkAudioCarrierInfo? ProbeStream(Stream source, long origin, BinkAudioCarrierProfile profile,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var end = source.Length;
        cancellationToken.ThrowIfCancellationRequested();
        if (origin < 0 || origin > end)
        {
            throw new IOException("The Bink source position is outside its readable extent.");
        }
        var length = end - origin;
        if (length < FrameIndexOffset + sizeof(uint) || length > Array.MaxLength)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[FrameIndexOffset];
        if (!TryReadFully(source, header, cancellationToken))
        {
            return null;
        }
        var info = ProbeHeader(header, length, profile, out var frameIndexEnd);
        if (info == null)
        {
            return null;
        }

        Span<byte> indexes = stackalloc byte[IndexBufferSize];
        long index = 0;
        long previousOffset = -1;
        long maximumFrameSpan = 0;
        while (index <= info.FrameCount)
        {
            var count = (int)Math.Min(indexes.Length / sizeof(uint), (long)info.FrameCount + 1 - index);
            var block = indexes[..(count * sizeof(uint))];
            if (!TryReadFully(source, block, cancellationToken))
            {
                return null;
            }
            for (var word = 0; word < count; word++, index++)
            {
                var rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(block[(word * sizeof(uint))..]);
                if (!AcceptIndexOffset(rawOffset, index, frameIndexEnd, length, ref previousOffset, ref maximumFrameSpan))
                {
                    return null;
                }
            }
        }

        if (!IsCompleteIndex(info, length, previousOffset, maximumFrameSpan) || source.Length != end)
        {
            return null;
        }
        source.Position = end - 1;
        if (!TryReadFully(source, header[..1], cancellationToken))
        {
            return null;
        }
        var stableExtent = source.Length == end;
        cancellationToken.ThrowIfCancellationRequested();
        return stableExtent ? info : null;
    }

    /// <summary>Applies the same fixed header/profile rules to a span or a streamed header.</summary>
    /// <param name="header">At least the fixed header and track metadata for a candidate.</param>
    /// <param name="length">The complete carrier extent.</param>
    /// <param name="profile">The exact DEE or SMO profile.</param>
    /// <param name="frameIndexEnd">The first permitted frame position, when admitted.</param>
    /// <returns>Authored metadata pending index validation, or null.</returns>
    private static BinkAudioCarrierInfo? ProbeHeader(ReadOnlySpan<byte> header, long length,
        BinkAudioCarrierProfile profile, out long frameIndexEnd)
    {
        frameIndexEnd = 0;
        if (length < FrameIndexOffset + sizeof(uint) || header.Length < FrameIndexOffset
            || !header[..4].SequenceEqual("BIKi"u8))
        {
            return null;
        }
        var declaredPayloadSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if ((long)declaredPayloadSize + 8 != length)
        {
            return null;
        }
        var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        var largestFrameSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (frameCount == 0 || BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) != frameCount
            || largestFrameSize == 0)
        {
            return null;
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) != 4
            || BinaryPrimitives.ReadUInt32LittleEndian(header[24..]) != 4
            || BinaryPrimitives.ReadUInt32LittleEndian(header[28..]) != 15
            || BinaryPrimitives.ReadUInt32LittleEndian(header[32..]) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(header[36..]) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(header[40..]) != 1)
        {
            return null;
        }
        var maximumDecodedAudioSize = BinaryPrimitives.ReadUInt32LittleEndian(header[44..]);
        var sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(header[48..]);
        var audioFlags = BinaryPrimitives.ReadUInt16LittleEndian(header[50..]);
        var trackId = BinaryPrimitives.ReadUInt32LittleEndian(header[52..]);
        if (maximumDecodedAudioSize == 0 || trackId != 0 || !MatchesAudioProfile(profile, sampleRate, audioFlags))
        {
            return null;
        }
        frameIndexEnd = FrameIndexOffset + ((long)frameCount + 1) * sizeof(uint);
        if (frameIndexEnd >= length)
        {
            return null;
        }
        return new BinkAudioCarrierInfo(sampleRate, audioFlags == 0x7000 ? 2 : 1, frameCount,
            frameCount / 15d, largestFrameSize, maximumDecodedAudioSize);
    }

    /// <summary>Validates one original index word while retaining only the preceding offset and maximum span.</summary>
    /// <param name="rawOffset">The authored offset including its key-frame bit.</param>
    /// <param name="index">The original zero-based index, including the final sentinel.</param>
    /// <param name="frameIndexEnd">The exact first frame position.</param>
    /// <param name="length">The complete carrier extent.</param>
    /// <param name="previousOffset">The prior accepted offset, initially minus one.</param>
    /// <param name="maximumFrameSpan">The largest accepted adjacent difference.</param>
    /// <returns>Whether this word preserves all original index rules.</returns>
    private static bool AcceptIndexOffset(uint rawOffset, long index, long frameIndexEnd, long length,
        ref long previousOffset, ref long maximumFrameSpan)
    {
        var offset = rawOffset & ~1U;
        if (index == 0 && ((rawOffset & 1) == 0 || offset != frameIndexEnd))
        {
            return false;
        }
        if (offset < frameIndexEnd || offset > length || offset < previousOffset)
        {
            return false;
        }
        if (previousOffset >= 0)
        {
            maximumFrameSpan = Math.Max(maximumFrameSpan, offset - previousOffset);
        }
        previousOffset = offset;
        return true;
    }

    /// <summary>Requires the authored EOF sentinel and largest-frame declaration to match the accepted index.</summary>
    /// <param name="info">The admitted fixed metadata.</param>
    /// <param name="length">The complete carrier extent.</param>
    /// <param name="lastOffset">The accepted sentinel offset.</param>
    /// <param name="maximumFrameSpan">The measured maximum adjacent difference.</param>
    /// <returns>Whether both final index conditions match.</returns>
    private static bool IsCompleteIndex(BinkAudioCarrierInfo info, long length, long lastOffset, long maximumFrameSpan)
        => lastOffset == length && maximumFrameSpan == info.LargestFrameSize;

    /// <summary>Fills bounded metadata memory, distinguishing physical EOF from original source exceptions.</summary>
    /// <param name="source">The borrowed cursor.</param>
    /// <param name="destination">The fixed caller-provided metadata buffer.</param>
    /// <param name="cancellationToken">Cancellation observed on either side of each read.</param>
    /// <returns>False only when the source reports EOF before the buffer is complete.</returns>
    private static bool TryReadFully(Stream source, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(destination);
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)read > (uint)destination.Length)
            {
                throw new IOException("The Bink source returned an invalid read count.");
            }
            if (read == 0)
            {
                return false;
            }
            destination = destination[read..];
        }
        return true;
    }

    /// <summary>Retains the exact measured sample-rate/channel-flag combinations for each carrier family.</summary>
    /// <param name="profile">The requested strict family.</param>
    /// <param name="sampleRate">The authored sample rate.</param>
    /// <param name="flags">The authored codec/channel flags.</param>
    /// <returns>Whether the original family rules admit the pair.</returns>
    private static bool MatchesAudioProfile(BinkAudioCarrierProfile profile, int sampleRate, ushort flags)
    {
        return profile switch
        {
            BinkAudioCarrierProfile.Thps4Dee =>
                sampleRate is 11_025 or 22_050 or 44_100 && flags is 0x5000 or 0x7000,
            BinkAudioCarrierProfile.Thps4Smo =>
                sampleRate is 44_100 or 48_000 && flags == 0x7000,
            _ => false
        };
    }
}
