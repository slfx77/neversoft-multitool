namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Emits RGB frames in the original reference/B-frame presentation order over eager or indexed compressed input.</summary>
internal sealed class Vid1PresentationFrameProvider
{
    private readonly Vid1Decoder _decoder;
    private readonly int _width;
    private readonly int _height;
    private readonly int _frameCount;
    private readonly Func<int, CancellationToken, Vid1VideoFrame> _readFrame;
    private readonly int _frameByteLength;
    private int _decodeIndex;
    private bool _emittedInitialReference;
    private byte[]? _heldReferenceBuffer;
    private int _heldReferenceFrameIndex = -1;
    private byte[]? _scratchBuffer;

    /// <summary>Retains the eager document used by existing diagnostic callers.</summary>
    /// <param name="file">Complete parsed frames and their original metadata.</param>
    public Vid1PresentationFrameProvider(Vid1VideoFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        _width = file.Width;
        _height = file.Height;
        _frameCount = file.Frames.Count;
        _readFrame = (index, _) => file.Frames[index];
        _frameByteLength = file.Width * file.Height * 3;
        _decoder = new Vid1Decoder(file);
    }

    /// <summary>Reads only the next required compressed packet from the retained production input.</summary>
    /// <param name="header">Original dimensions and complete frame census, without thumbnail admission limits.</param>
    /// <param name="readFrame">Loads one exact decode-order frame with its inherited sprite metadata.</param>
    internal Vid1PresentationFrameProvider(Vid1VideoHeader header,
        Func<int, CancellationToken, Vid1VideoFrame> readFrame)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(readFrame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.FrameCount);
        _width = header.Width;
        _height = header.Height;
        _frameCount = header.FrameCount;
        _readFrame = readFrame;
        _frameByteLength = checked(header.Width * header.Height * 3);
        _decoder = new Vid1Decoder(header.Width, header.Height);
    }

    /// <summary>Returns one independently owned RGB presentation frame, or null after the complete census.</summary>
    /// <param name="cancellationToken">Cancels packet reads and macroblocks; an interrupted provider is discarded.</param>
    public Vid1DecodedFrame? DecodeNextFrame(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_decodeIndex >= _frameCount)
            {
                if (_heldReferenceFrameIndex < 0 || _heldReferenceBuffer == null)
                {
                    return null;
                }

                var heldBuffer = TakeHeldReferenceBuffer();
                var frameIndex = _heldReferenceFrameIndex;
                _heldReferenceFrameIndex = -1;
                return new Vid1DecodedFrame(frameIndex, _width, _height, heldBuffer);
            }

            var frame = _readFrame(_decodeIndex++, cancellationToken);
            if (frame.PreambleClass == 2)
            {
                var rgb = new byte[_frameByteLength];
                _decoder.DecodeFrameToRgb(frame, rgb, cancellationToken);
                return new Vid1DecodedFrame(frame.Index, _width, _height, rgb);
            }

            if (!_emittedInitialReference)
            {
                var rgb = new byte[_frameByteLength];
                _decoder.DecodeFrameToRgb(frame, rgb, cancellationToken);
                _emittedInitialReference = true;
                return new Vid1DecodedFrame(frame.Index, _width, _height, rgb);
            }

            EnsureHeldReferenceBuffer();
            if (_heldReferenceFrameIndex < 0)
            {
                _decoder.DecodeFrameToRgb(frame, _heldReferenceBuffer, cancellationToken);
                _heldReferenceFrameIndex = frame.Index;
                continue;
            }

            EnsureScratchBuffer();
            _decoder.DecodeFrameToRgb(frame, _scratchBuffer, cancellationToken);

            var outputBuffer = TakeHeldReferenceBuffer();
            var outputFrameIndex = _heldReferenceFrameIndex;
            _heldReferenceBuffer = _scratchBuffer;
            _scratchBuffer = null;
            _heldReferenceFrameIndex = frame.Index;
            return new Vid1DecodedFrame(outputFrameIndex, _width, _height, outputBuffer);
        }
    }

    /// <summary>Writes the next presentation frame into caller-owned RGB storage.</summary>
    /// <param name="destination">A complete tightly packed RGB24 image.</param>
    /// <param name="frameIndex">Receives the original decode index, or minus one at EOF.</param>
    /// <param name="cancellationToken">Cancels packet reads and macroblocks before the caller writes another frame.</param>
    /// <returns>Whether a complete presentation frame was emitted.</returns>
    internal bool TryDecodeNextFrame(Span<byte> destination, out int frameIndex,
        CancellationToken cancellationToken = default)
    {
        if (destination.Length < _frameByteLength)
        {
            throw new ArgumentException($"Destination must be at least {_frameByteLength} bytes", nameof(destination));
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_decodeIndex >= _frameCount)
            {
                if (_heldReferenceFrameIndex >= 0 && _heldReferenceBuffer != null)
                {
                    _heldReferenceBuffer.AsSpan(0, _frameByteLength).CopyTo(destination);
                    frameIndex = _heldReferenceFrameIndex;
                    _heldReferenceFrameIndex = -1;
                    return true;
                }

                frameIndex = -1;
                return false;
            }

            var frame = _readFrame(_decodeIndex++, cancellationToken);
            if (frame.PreambleClass == 2)
            {
                _decoder.DecodeFrameToRgb(frame, destination, cancellationToken);
                frameIndex = frame.Index;
                return true;
            }

            if (!_emittedInitialReference)
            {
                _decoder.DecodeFrameToRgb(frame, destination, cancellationToken);
                _emittedInitialReference = true;
                frameIndex = frame.Index;
                return true;
            }

            EnsureHeldReferenceBuffer();
            EnsureScratchBuffer();
            if (_heldReferenceFrameIndex < 0)
            {
                _decoder.DecodeFrameToRgb(frame, _heldReferenceBuffer, cancellationToken);
                _heldReferenceFrameIndex = frame.Index;
                continue;
            }

            _decoder.DecodeFrameToRgb(frame, _scratchBuffer, cancellationToken);
            _heldReferenceBuffer.AsSpan(0, _frameByteLength).CopyTo(destination);

            (_heldReferenceBuffer, _scratchBuffer) = (_scratchBuffer, _heldReferenceBuffer);
            frameIndex = _heldReferenceFrameIndex;
            _heldReferenceFrameIndex = frame.Index;
            return true;
        }
    }

    /// <summary>Allocates the one held reference image only when presentation reordering requires it.</summary>
    private void EnsureHeldReferenceBuffer()
    {
        _heldReferenceBuffer ??= new byte[_frameByteLength];
    }

    /// <summary>Allocates the reusable image used while the previous reference is presented.</summary>
    private void EnsureScratchBuffer()
    {
        _scratchBuffer ??= new byte[_frameByteLength];
    }

    /// <summary>Transfers the completed held image to an allocating caller.</summary>
    /// <returns>The held RGB image, which is no longer retained by this provider.</returns>
    private byte[] TakeHeldReferenceBuffer()
    {
        var buffer = _heldReferenceBuffer;
        _heldReferenceBuffer = null;
        return buffer ?? throw new InvalidOperationException("Held reference buffer was not available.");
    }
}
