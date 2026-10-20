namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Advances through an already validated, catalog-owned encoded wave with one decoded frame.
///     The optional checkpoint replays the originally decoded loop samples, including a partial frame.
/// </summary>
/// <remarks>
///     Each enumeration owns a separate cursor. Encoded memory and its fresh parsed book remain retained;
///     this cursor neither reopens a source nor applies the engine's ALADPCM loop-state interpretation.
/// </remarks>
internal sealed class N64AdpcmCursor
{
    private readonly ReadOnlyMemory<byte> _encodedFrames;
    private readonly N64SoundToolsAdpcmBook _book;
    private readonly int? _loopStart;
    private readonly short[] _history = new short[N64AdpcmDecoder.SamplesPerSubvector];
    private readonly short[] _frame = new short[N64AdpcmDecoder.SamplesPerFrame];
    private readonly short[]? _loopHistory;
    private readonly short[]? _loopFrame;
    private int _nextEncodedOffset;
    private int _frameOffset = N64AdpcmDecoder.SamplesPerFrame;
    private int _nextSampleIndex;
    private int _loopNextEncodedOffset;
    private int _loopFrameOffset;
    private bool _hasLoopCheckpoint;

    /// <summary>Retains prevalidated input and reserves at most one frame/history checkpoint.</summary>
    internal N64AdpcmCursor(ReadOnlyMemory<byte> encodedFrames, N64SoundToolsAdpcmBook book, int? loopStart)
    {
        _encodedFrames = encodedFrames;
        _book = book;
        _loopStart = loopStart;
        if (loopStart.HasValue)
        {
            _loopHistory = new short[N64AdpcmDecoder.SamplesPerSubvector];
            _loopFrame = new short[N64AdpcmDecoder.SamplesPerFrame];
        }
    }

    /// <summary>Returns the next original source sample or restores the captured loop start.</summary>
    internal short ReadSample(int sourceIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceIndex != _nextSampleIndex)
        {
            if (!_hasLoopCheckpoint || sourceIndex != _loopStart)
            {
                throw new InvalidOperationException("N64 PCM cursor only supports advancing samples or its captured loop start");
            }

            _loopHistory!.CopyTo(_history, 0);
            _loopFrame!.CopyTo(_frame, 0);
            _nextEncodedOffset = _loopNextEncodedOffset;
            _frameOffset = _loopFrameOffset;
            _nextSampleIndex = sourceIndex;
        }

        if (_frameOffset == N64AdpcmDecoder.SamplesPerFrame)
        {
            N64AdpcmDecoder.DecodeFrame(_encodedFrames.Span.Slice(_nextEncodedOffset, N64AdpcmDecoder.FrameSize),
                _book, _history, _frame);
            _nextEncodedOffset += N64AdpcmDecoder.FrameSize;
            _frameOffset = 0;
        }

        if (!_hasLoopCheckpoint && sourceIndex == _loopStart)
        {
            _history.CopyTo(_loopHistory!, 0);
            _frame.CopyTo(_loopFrame!, 0);
            _loopNextEncodedOffset = _nextEncodedOffset;
            _loopFrameOffset = _frameOffset;
            _hasLoopCheckpoint = true;
        }

        _nextSampleIndex++;
        return _frame[_frameOffset++];
    }
}
