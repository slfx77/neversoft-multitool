namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Indexes VID1 headers and reads one compressed frame at a time through the existing codec parser.</summary>
/// <remarks>The caller retains an immutable readable, seekable source and serializes operations on its cursor.
/// Index storage grows with the frame count; packet memory grows with the largest requested frame, not the movie.
/// Playback admission deliberately does not use the thumbnail dimension or compressed-packet limits.</remarks>
internal sealed class Vid1VideoStream
{
    private readonly Stream _source;
    private readonly long _length;
    private readonly List<Vid1IndexedVideoFrame> _frames;

    /// <summary>Retains the completed metadata index while borrowing the caller's protected source.</summary>
    /// <param name="source">Source that remains open and immutable for the index lifetime.</param>
    /// <param name="length">Source extent used during indexing.</param>
    /// <param name="header">Original validated dimensions, frame count and rate.</param>
    /// <param name="variant">Original filename and complete frame-tag classification.</param>
    /// <param name="hasAudio">Whether HEAD contains an extent-checked audio header.</param>
    /// <param name="frames">Small per-frame descriptors, with no retained compressed packets.</param>
    private Vid1VideoStream(Stream source, long length, Vid1VideoHeader header, Vid1VideoVariant variant,
        bool hasAudio, List<Vid1IndexedVideoFrame> frames)
    {
        _source = source;
        _length = length;
        Header = header;
        Variant = variant;
        HasAudio = hasAudio;
        _frames = frames;
    }

    /// <summary>Gets the original coded dimensions, complete frame count and rational frame rate.</summary>
    internal Vid1VideoHeader Header { get; }

    /// <summary>Gets the existing classification, including original-basename overrides.</summary>
    internal Vid1VideoVariant Variant { get; }

    /// <summary>Gets playback's complete HEAD audio presence; conversion-mode callers probe audio independently instead.</summary>
    internal bool HasAudio { get; }

    /// <summary>Checks container extents and bounded frame prefixes without loading compressed frame bodies.</summary>
    /// <param name="source">Borrowed readable, seekable source protected from concurrent cursor use and mutation.</param>
    /// <param name="sourceName">Original name used by existing variant rules.</param>
    /// <param name="cancellationToken">Cancels indexing and each bounded read.</param>
    /// <returns>The validated index; ownership of the source remains with the caller.</returns>
    /// <exception cref="ArgumentException">The source cannot read or seek.</exception>
    /// <exception cref="InvalidDataException">Container extents, metadata or the complete frame census are invalid.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static Vid1VideoStream Open(Stream source, string? sourceName,
        CancellationToken cancellationToken = default)
    {
        return OpenCore(source, sourceName, inspectAudioHeader: true, cancellationToken);
    }

    /// <summary>Indexes video with the eager converter's first-VIDH admission policy for optional HEAD data.</summary>
    /// <param name="source">Borrowed readable, seekable input retained throughout conversion.</param>
    /// <param name="sourceName">Original filename used by variant classification.</param>
    /// <param name="cancellationToken">Cancels bounded metadata and frame-prefix reads.</param>
    /// <returns>The complete video index; HasAudio is intentionally not an audio-presence contract in this mode.</returns>
    /// <remarks>Conversion probes audio separately through its existing parser. Damaged optional HEAD children after
    /// the first valid VIDH do not turn an otherwise valid legacy video-only conversion into a failure.</remarks>
    internal static Vid1VideoStream OpenForVideoConversion(Stream source, string? sourceName,
        CancellationToken cancellationToken = default)
    {
        return OpenCore(source, sourceName, inspectAudioHeader: false, cancellationToken);
    }

    /// <summary>Shares input validation and bounded indexing across explicit playback and conversion HEAD policies.</summary>
    /// <param name="source">The borrowed stable input cursor.</param>
    /// <param name="sourceName">Original filename for variant precedence.</param>
    /// <param name="inspectAudioHeader">Whether all HEAD children must be checked to establish audio presence.</param>
    /// <param name="cancellationToken">Cancellation for indexing and each bounded read.</param>
    /// <returns>The indexed video metadata without retaining packet bodies.</returns>
    private static Vid1VideoStream OpenCore(Stream source, string? sourceName, bool inspectAudioHeader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("A readable, seekable VID1 stream is required.", nameof(source));
        }
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Scan(source, sourceName, inspectAudioHeader, cancellationToken);
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("VID1 input is truncated.", error);
        }
        catch (OverflowException error)
        {
            throw new InvalidDataException("VID1 header contains an out-of-range value.", error);
        }
    }

    /// <summary>Materializes one indexed packet using the sprite state captured before that frame.</summary>
    /// <param name="index">Zero-based decode-order frame index.</param>
    /// <param name="cancellationToken">Cancels before allocation and between reads of at most 64 KiB.</param>
    /// <returns>The same complete frame metadata and bitstream windows as the eager parser.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the validated census.</exception>
    /// <exception cref="InvalidDataException">The borrowed source changed extent or became truncated.</exception>
    internal Vid1VideoFrame ReadFrame(int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = _frames[index];
        if (_source.Length != _length)
        {
            throw new InvalidDataException("VID1 source extent changed after indexing.");
        }
        if (entry.Size > Array.MaxLength)
        {
            throw new NotSupportedException("VID1 frame exceeds the codec's addressable packet array.");
        }
        var bytes = new byte[entry.Size];
        try
        {
            Vid1PosterReader.ReadAt(_source, entry.Offset, bytes, cancellationToken);
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("VID1 indexed frame is truncated.", error);
        }
        var points = entry.SpritePointCountBefore;
        var accuracy = entry.SpriteWarpAccuracyBefore;
        var frame = Vid1VideoFile.ReadPosterFrame(bytes, index, ref points, ref accuracy);
        cancellationToken.ThrowIfCancellationRequested();
        return frame;
    }

    /// <summary>Returns safe-anchor metadata without reading or allocating a compressed packet.</summary>
    /// <param name="index">Zero-based decode-order frame index.</param>
    /// <returns>The existing preamble, partial-header and coded-payload classification.</returns>
    internal Vid1SeekFrameInfo GetSeekFrameInfo(int index) => _frames[index].SeekInfo;

    /// <summary>Builds descriptors incrementally from validated frames, never allocating from a declared frame count.</summary>
    /// <param name="source">Stable borrowed input cursor.</param>
    /// <param name="sourceName">Original name for variant precedence.</param>
    /// <param name="inspectAudioHeader">Whether the complete HEAD is required, or the first valid VIDH ends header admission.</param>
    /// <param name="token">Cancellation for every header read and census step.</param>
    /// <returns>A complete index with inherited state but no compressed packet bodies.</returns>
    private static Vid1VideoStream Scan(Stream source, string? sourceName, bool inspectAudioHeader, CancellationToken token)
    {
        var length = source.Length;
        var root = Vid1PosterReader.ReadChunk(source, 0, length, token);
        if (root.Tag != "VID1")
        {
            throw new InvalidDataException("VID1 root chunk is missing.");
        }
        var head = Vid1PosterReader.ReadChunk(source, root.End, length, token);
        if (head.Tag != "HEAD" || head.Size < 12)
        {
            throw new InvalidDataException("VID1 HEAD chunk is missing or truncated.");
        }
        var (header, hasAudio) = ReadHeader(source, head, inspectAudioHeader, token);
        var classifier = new Vid1VariantClassifier(sourceName);
        List<Vid1IndexedVideoFrame> frames = [];
        int? points = null;
        int? accuracy = null;
        var offset = head.End;
        while (length - offset >= 8)
        {
            token.ThrowIfCancellationRequested();
            if (Vid1PosterReader.StartsZeroPadding(source, offset, length, token))
            {
                break;
            }
            var frame = Vid1PosterReader.ReadChunk(source, offset, length, token);
            if (frame.Tag != "FRAM") // Preserve the eager parser's ignored non-FRAM trailer.
            {
                break;
            }
            var childOffset = frame.Offset + 0x20;
            while (frame.End - childOffset >= 8)
            {
                var child = Vid1PosterReader.ReadChunk(source, childOffset, frame.End, token);
                childOffset = child.End;
                if (child.Tag != "VIDD")
                {
                    continue;
                }
                if (frames.Count >= header.FrameCount)
                {
                    throw new InvalidDataException("VID1 frame count does not match its header.");
                }
                var beforePoints = points;
                var beforeAccuracy = accuracy;
                var prefix = new byte[Math.Min(child.Size, Vid1VideoFile.MaximumFrameHeaderBytes)];
                Vid1PosterReader.ReadAt(source, child.Offset, prefix, token);
                var parsed = Vid1VideoFile.ReadFrameHeaderPrefix(prefix, frames.Count, ref points, ref accuracy);
                classifier.Add(parsed.Tag16);
                frames.Add(new Vid1IndexedVideoFrame(child.Offset, child.Size, beforePoints, beforeAccuracy,
                    new Vid1SeekFrameInfo(parsed.PreambleClass, parsed.IsPartial, parsed.CodedPayload.Length > 0)));
            }
            if (childOffset < frame.End && !Vid1PosterReader.IsZeroRange(source, childOffset, frame.End, token))
            {
                throw new InvalidDataException("VID1 FRAM child header is truncated.");
            }
            offset = frame.End;
        }
        if (frames.Count != header.FrameCount)
        {
            throw new InvalidDataException("VID1 frame count does not match its header.");
        }
        token.ThrowIfCancellationRequested();
        return new Vid1VideoStream(source, length, header, classifier.Variant, hasAudio, frames);
    }

    /// <summary>Uses the first VIDH parser, optionally checking all HEAD children for playback audio-presence admission.</summary>
    /// <param name="source">Stable borrowed input cursor.</param>
    /// <param name="head">Validated HEAD container extent.</param>
    /// <param name="inspectAudioHeader">Whether optional children after VIDH are inspected for playback audio presence.</param>
    /// <param name="token">Cancellation before each bounded header or padding read.</param>
    /// <returns>The original video metadata and whether an AUDH child is present.</returns>
    private static (Vid1VideoHeader Header, bool HasAudio) ReadHeader(Stream source, Vid1PosterChunk head,
        bool inspectAudioHeader, CancellationToken token)
    {
        Vid1VideoHeader? header = null;
        var hasAudio = false;
        var offset = head.Offset + 12;
        while (head.End - offset >= 8)
        {
            if (Vid1PosterReader.StartsZeroPadding(source, offset, head.End, token))
            {
                break;
            }
            var child = Vid1PosterReader.ReadChunk(source, offset, head.End, token);
            if (child.Tag == "AUDH")
            {
                hasAudio = true;
            }
            if (child.Tag == "VIDH" && header is null)
            {
                if (child.Size < 0x20)
                {
                    throw new InvalidDataException("VIDH chunk is too small.");
                }
                var prefix = new byte[0x20];
                Vid1PosterReader.ReadAt(source, child.Offset, prefix, token);
                header = Vid1VideoFile.ReadPosterHeader(prefix);
                if (!inspectAudioHeader)
                {
                    return (header, false);
                }
            }
            offset = child.End;
        }
        if (offset < head.End && !Vid1PosterReader.IsZeroRange(source, offset, head.End, token))
        {
            throw new InvalidDataException("VID1 HEAD child header is truncated.");
        }
        return (header ?? throw new InvalidDataException("VID1 chunk VIDH not found."), hasAudio);
    }
}
