namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Reads increasing compressed-frame indices from a borrowed stream without a retained frame array.</summary>
internal sealed class Vid1PosterFrames
{
    /// <summary>Maximum compressed frames parsed during one bounded decode pass, including reorder lookahead.</summary>
    internal const int MaximumDecodedFrames = 256;
    private readonly Stream _input;
    private readonly Vid1PosterScan _scan;
    private long _nextFrameOffset;
    private long _childOffset;
    private long _parentEnd;
    private int _nextIndex;
    private int? _spritePointCount;
    private int? _spriteWarpAccuracy;

    /// <summary>Borrows the stable input and initializes a sequential compressed-frame cursor.</summary>
    /// <param name="input">Caller-owned readable seekable input.</param>
    /// <param name="scan">Validated metadata and source extents.</param>
    internal Vid1PosterFrames(Stream input, Vid1PosterScan scan)
    {
        _input = input;
        _scan = scan;
        Reset();
    }

    /// <summary>Resets the cursor and inherited sprite-header state without reading or disposing input.</summary>
    internal void Reset()
    {
        _nextFrameOffset = _scan.FramesOffset;
        _childOffset = 0;
        _parentEnd = 0;
        _nextIndex = 0;
        _spritePointCount = null;
        _spriteWarpAccuracy = null;
    }

    /// <summary>Reads exactly the next requested decode index using bounded payload allocation.</summary>
    /// <param name="index">Next increasing decode index, reset to zero by the owner before another pass.</param>
    /// <param name="token">Cancels chunk reads and parser boundaries.</param>
    /// <returns>The parsed frame; this cursor does not retain it after return.</returns>
    /// <exception cref="InvalidOperationException">The caller requested a nonsequential index.</exception>
    /// <exception cref="NotSupportedException">The pass or compressed frame exceeds the poster budget.</exception>
    /// <exception cref="InvalidDataException">The input extent or chunk data changed or is malformed.</exception>
    internal Vid1VideoFrame Read(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (index != _nextIndex) throw new InvalidOperationException("VID1 poster frame access must be sequential.");
        if (index >= MaximumDecodedFrames) throw new NotSupportedException("VID1 poster decoding exceeds the frame budget.");
        if (_input.Length != _scan.SourceLength) throw new InvalidDataException("VID1 source length changed after inspection.");
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_parentEnd - _childOffset < 8)
                {
                    if (_childOffset < _parentEnd && !Vid1PosterReader.IsZeroRange(_input, _childOffset, _parentEnd, token))
                        throw new InvalidDataException("VID1 FRAM child header is truncated.");
                    var parent = Vid1PosterReader.ReadChunk(_input, _nextFrameOffset, _scan.SourceLength, token);
                    if (parent.Tag != "FRAM") throw new InvalidDataException("VID1 frame data is missing.");
                    _parentEnd = parent.End;
                    _childOffset = checked(parent.Offset + 0x20);
                    _nextFrameOffset = parent.End;
                    continue;
                }
                var chunk = Vid1PosterReader.ReadChunk(_input, _childOffset, _parentEnd, token);
                _childOffset = chunk.End;
                if (chunk.Tag != "VIDD") continue;
                if (chunk.Size > Vid1PosterReader.MaximumFrameBytes)
                    throw new NotSupportedException("VID1 compressed frame exceeds the poster allocation limit.");
                var bytes = new byte[chunk.Size];
                Vid1PosterReader.ReadAt(_input, chunk.Offset, bytes, token);
                var frame = Vid1VideoFile.ReadPosterFrame(bytes, index, ref _spritePointCount, ref _spriteWarpAccuracy);
                token.ThrowIfCancellationRequested();
                _nextIndex++;
                return frame;
            }
        }
        catch (EndOfStreamException error) { throw new InvalidDataException("VID1 poster frame is truncated.", error); }
    }
}
