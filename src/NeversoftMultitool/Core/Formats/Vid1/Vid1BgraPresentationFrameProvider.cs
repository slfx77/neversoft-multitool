namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>
///     Emits frames in PRESENTATION order (B-frames immediately, reference
///     frames held one step for reorder) as BGRA buffers.
///     With <c>enableSeekAnchors</c>, it also supports seeking: reference-state
///     snapshots are captured every N emissions while decoding advances, and
///     <see cref="SeekToEmissionOrdinal" /> resumes from the best of {current
///     position, nearest anchor, nearest safe intra frame, stream start}, then
///     fast-forwards with plane-only decodes (no BGRA conversion). The held
///     presentation frame's BGRA is regenerated lazily from the reference
///     planes — the held frame is always the last promoted reference, because
///     B-frames never promote.
/// </summary>
internal sealed class Vid1BgraPresentationFrameProvider
{
    private readonly Vid1SeekAnchorIndex? _anchors;
    private readonly Vid1Decoder _decoder;
    private readonly int _width;
    private readonly int _height;
    private readonly int _frameCount;
    private readonly Func<int, CancellationToken, Vid1VideoFrame> _readFrame;
    private readonly Func<int, Vid1SeekFrameInfo>? _getSeekInfo;
    private readonly bool _randomAccess;
    private readonly int _frameByteLength;
    private int _decodeIndex;
    private int _emissionOrdinal;
    private bool _emittedInitialReference;
    private bool _heldBgraStale;
    private byte[]? _heldReferenceBuffer;
    private int _heldReferenceFrameIndex = -1;
    private int[]? _intraFramePositions;
    private byte[]? _scratchBuffer;

    /// <summary>Retains the existing random-access compressed frames and optional seek anchors.</summary>
    /// <param name="file">The complete parsed video.</param>
    /// <param name="enableSeekAnchors">Whether to retain bounded seek-state anchors.</param>
    /// <param name="options">Fixed decoder settings, or null for existing playback and conversion behavior.</param>
    public Vid1BgraPresentationFrameProvider(Vid1VideoFile file, bool enableSeekAnchors = false,
        Vid1DecoderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        _width = file.Width;
        _height = file.Height;
        _frameCount = file.Frames.Count;
        _readFrame = (index, _) => file.Frames[index];
        _getSeekInfo = index =>
        {
            var frame = file.Frames[index];
            return new Vid1SeekFrameInfo(frame.PreambleClass, frame.IsPartial, frame.CodedPayload.Length > 0);
        };
        _randomAccess = true;
        _frameByteLength = file.Width * file.Height * 4;
        _decoder = options is null ? new Vid1Decoder(file) : new Vid1Decoder(file.Width, file.Height, options);
        _anchors = enableSeekAnchors ? new Vid1SeekAnchorIndex() : null;
    }

    /// <summary>Retains production random access and optional seek anchors over caller-owned indexed compressed input.</summary>
    /// <param name="header">Validated original dimensions, count and timing; production has no poster admission limits.</param>
    /// <param name="readFrame">Loads one exact decode-order frame while honoring caller cancellation.</param>
    /// <param name="getSeekInfo">Returns indexed header metadata without reading compressed packets.</param>
    /// <param name="enableSeekAnchors">Whether to retain the existing bounded reference-state anchors.</param>
    /// <param name="options">Fixed decoder settings, or null for the existing environment-based behavior.</param>
    internal Vid1BgraPresentationFrameProvider(Vid1VideoHeader header,
        Func<int, CancellationToken, Vid1VideoFrame> readFrame, Func<int, Vid1SeekFrameInfo> getSeekInfo,
        bool enableSeekAnchors = false, Vid1DecoderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(readFrame);
        ArgumentNullException.ThrowIfNull(getSeekInfo);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.FrameCount);
        _width = header.Width;
        _height = header.Height;
        _frameCount = header.FrameCount;
        _readFrame = readFrame;
        _getSeekInfo = getSeekInfo;
        _randomAccess = true;
        _frameByteLength = checked(header.Width * header.Height * 4);
        _decoder = new Vid1Decoder(header.Width, header.Height, options);
        _anchors = enableSeekAnchors ? new Vid1SeekAnchorIndex() : null;
    }

    /// <summary>Uses the same presentation ordering with a caller-owned sequential frame reader.</summary>
    /// <param name="header">Validated dimensions and count, admitted before decoder allocation.</param>
    /// <param name="readFrame">Reads the requested increasing decode index with cancellation; the caller resets it before resetting this provider.</param>
    /// <param name="options">Fixed decoder settings retained through every reset and presentation step.</param>
    /// <remarks>Random-access anchor seeking is unavailable; the owner may reset and advance sequentially.</remarks>
    internal Vid1BgraPresentationFrameProvider(Vid1VideoHeader header,
        Func<int, CancellationToken, Vid1VideoFrame> readFrame, Vid1DecoderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(readFrame);
        Vid1PosterReader.AdmitDimensions(header.Width, header.Height);
        _width = header.Width;
        _height = header.Height;
        _frameCount = header.FrameCount;
        _readFrame = readFrame;
        _frameByteLength = checked(header.Width * header.Height * 4);
        _decoder = new Vid1Decoder(header.Width, header.Height, options);
    }

    /// <summary>Emits the next presentation frame in its own BGRA buffer, retaining reference-frame reordering.</summary>
    /// <param name="cancellationToken">Cancels frame reads and decoding; reset the frame owner and provider after interruption.</param>
    /// <returns>The next owned frame buffer, or null after every declared frame is emitted.</returns>
    public Vid1DecodedBgraFrame? DecodeNextFrame(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RegenerateHeldBgraIfStale();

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
                _emissionOrdinal++;
                return new Vid1DecodedBgraFrame(frameIndex, _width, _height, heldBuffer);
            }

            var frame = _readFrame(_decodeIndex++, cancellationToken);
            if (frame.PreambleClass == 2)
            {
                var bgra = new byte[_frameByteLength];
                _decoder.DecodeFrameToBgra(frame, bgra, cancellationToken);
                _emissionOrdinal++;
                return new Vid1DecodedBgraFrame(frame.Index, _width, _height, bgra);
            }

            if (!_emittedInitialReference)
            {
                var bgra = new byte[_frameByteLength];
                _decoder.DecodeFrameToBgra(frame, bgra, cancellationToken);
                _emittedInitialReference = true;
                _emissionOrdinal++;
                return new Vid1DecodedBgraFrame(frame.Index, _width, _height, bgra);
            }

            EnsureHeldReferenceBuffer();
            if (_heldReferenceFrameIndex < 0)
            {
                _decoder.DecodeFrameToBgra(frame, _heldReferenceBuffer, cancellationToken);
                _heldReferenceFrameIndex = frame.Index;
                continue;
            }

            EnsureScratchBuffer();
            _decoder.DecodeFrameToBgra(frame, _scratchBuffer, cancellationToken);

            var outputBuffer = TakeHeldReferenceBuffer();
            var outputFrameIndex = _heldReferenceFrameIndex;
            _heldReferenceBuffer = _scratchBuffer;
            _scratchBuffer = null;
            _heldReferenceFrameIndex = frame.Index;
            _emissionOrdinal++;
            return new Vid1DecodedBgraFrame(outputFrameIndex, _width, _height, outputBuffer);
        }
    }

    /// <summary>Emits the next presentation frame into caller-owned BGRA storage without changing frame ordering.</summary>
    /// <param name="destination">Storage for the complete tightly packed coded frame.</param>
    /// <param name="frameIndex">Receives the original decode index of the presented frame, or minus one at EOF.</param>
    /// <param name="cancellationToken">Cancels frame reads and decoding; an interrupted pass requires an owner/provider reset.</param>
    /// <returns>Whether a presentation frame was emitted.</returns>
    internal bool TryDecodeNextFrame(Span<byte> destination, out int frameIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (destination.Length < _frameByteLength)
        {
            throw new ArgumentException($"Destination must be at least {_frameByteLength} bytes", nameof(destination));
        }

        RegenerateHeldBgraIfStale();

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
                    CompleteEmission();
                    return true;
                }

                frameIndex = -1;
                return false;
            }

            var frame = _readFrame(_decodeIndex++, cancellationToken);
            if (frame.PreambleClass == 2)
            {
                _decoder.DecodeFrameToBgra(frame, destination, cancellationToken);
                frameIndex = frame.Index;
                CompleteEmission();
                return true;
            }

            if (!_emittedInitialReference)
            {
                _decoder.DecodeFrameToBgra(frame, destination, cancellationToken);
                _emittedInitialReference = true;
                frameIndex = frame.Index;
                CompleteEmission();
                return true;
            }

            EnsureHeldReferenceBuffer();
            EnsureScratchBuffer();
            if (_heldReferenceFrameIndex < 0)
            {
                _decoder.DecodeFrameToBgra(frame, _heldReferenceBuffer, cancellationToken);
                _heldReferenceFrameIndex = frame.Index;
                continue;
            }

            _decoder.DecodeFrameToBgra(frame, _scratchBuffer, cancellationToken);
            _heldReferenceBuffer.AsSpan(0, _frameByteLength).CopyTo(destination);

            (_heldReferenceBuffer, _scratchBuffer) = (_scratchBuffer, _heldReferenceBuffer);
            frameIndex = _heldReferenceFrameIndex;
            _heldReferenceFrameIndex = frame.Index;
            CompleteEmission();
            return true;
        }
    }

    /// <summary>Resets reference and presentation state; sequential callers also reset their compressed-frame cursor.</summary>
    public void Reset()
    {
        _decoder.Reset();
        _heldReferenceFrameIndex = -1;
        _emittedInitialReference = false;
        _decodeIndex = 0;
        _emissionOrdinal = 0;
        _heldBgraStale = false;
    }

    /// <summary>
    ///     Repositions so the NEXT emitted frame has the given presentation
    ///     ordinal. Returns the ordinal actually resumed at (== target unless
    ///     cancelled early or past end-of-stream, which returns -1).
    ///     <paramref name="isCancelled" /> is polled between frames so a newer
    ///     seek can supersede a scan in progress.
    /// </summary>
    /// <param name="target">The requested presentation ordinal.</param>
    /// <param name="isCancelled">The existing optional between-frame cancellation observer.</param>
    /// <param name="cancellationToken">Cancels metadata indexing, packet reads and macroblock replay with original token identity.</param>
    internal int SeekToEmissionOrdinal(int target, Func<bool>? isCancelled = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_randomAccess)
        {
            throw new NotSupportedException("Sequential VID1 frames require an owner reset before seeking.");
        }
        target = Math.Max(0, target);

        // Pick the cheapest valid starting point at or below the target.
        var bestStart = _emissionOrdinal <= target ? _emissionOrdinal : -1;

        var anchor = _anchors?.FindBestAtOrBelow(target);
        if (anchor != null && anchor.NextEmissionOrdinal > bestStart)
        {
            RestoreAnchor(anchor);
            bestStart = anchor.NextEmissionOrdinal;
        }

        // A later intra followed immediately by B-frames is not a stateless
        // restart point: those B-frames present before the intra and depend on
        // both the preceding and current reference. Safe indexed points either
        // are the initial reference or reach another reference before any B.
        var intra = FindIntraAtOrBelow(target, cancellationToken);
        if (intra > bestStart)
        {
            RestartAtIntraFrame(intra);
            bestStart = intra;
        }

        if (bestStart < 0)
        {
            Reset();
        }

        while (_emissionOrdinal < target)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isCancelled?.Invoke() == true)
            {
                break;
            }

            if (!TryAdvancePresentationOnly(cancellationToken))
            {
                RegenerateHeldBgraIfStale();
                return -1;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        RegenerateHeldBgraIfStale();
        return _emissionOrdinal;
    }

    /// <summary>
    ///     One presentation-order step without BGRA conversion — same held /
    ///     initial-reference bookkeeping as <see cref="TryDecodeNextFrame" />,
    ///     but the emitted pixels are discarded so only plane decodes run.
    /// </summary>
    /// <param name="cancellationToken">Cancels packet reads and plane decoding before another frame is consumed.</param>
    private bool TryAdvancePresentationOnly(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_decodeIndex >= _frameCount)
            {
                if (_heldReferenceFrameIndex < 0)
                {
                    return false;
                }

                _heldReferenceFrameIndex = -1;
                CompleteEmission();
                return true;
            }

            var frame = _readFrame(_decodeIndex++, cancellationToken);
            if (frame.PreambleClass == 2 || !_emittedInitialReference)
            {
                _decoder.DecodeFrameToPlanesOnly(frame, cancellationToken);
                if (frame.PreambleClass != 2)
                {
                    _emittedInitialReference = true;
                }

                CompleteEmission();
                return true;
            }

            if (_heldReferenceFrameIndex < 0)
            {
                _decoder.DecodeFrameToPlanesOnly(frame, cancellationToken);
                _heldReferenceFrameIndex = frame.Index;
                _heldBgraStale = true;
                continue;
            }

            _decoder.DecodeFrameToPlanesOnly(frame, cancellationToken);
            _heldReferenceFrameIndex = frame.Index;
            _heldBgraStale = true;
            CompleteEmission();
            return true;
        }
    }

    /// <summary>Advances presentation position and captures an anchor only when its existing owner requests one.</summary>
    private void CompleteEmission()
    {
        _emissionOrdinal++;
        if (_anchors == null || !_anchors.ShouldCapture(_emissionOrdinal))
        {
            return;
        }

        _anchors.Add(new Vid1SeekAnchor
        {
            DecodeIndex = _decodeIndex,
            EmittedInitialReference = _emittedInitialReference,
            HeldReferenceFrameIndex = _heldReferenceFrameIndex,
            NextEmissionOrdinal = _emissionOrdinal,
            State = _decoder.CaptureReferenceState()
        });
    }

    /// <summary>Restores an existing random-access decoder anchor and marks any held image for regeneration.</summary>
    /// <param name="anchor">Owned reference-state snapshot and presentation position.</param>
    private void RestoreAnchor(Vid1SeekAnchor anchor)
    {
        _decoder.RestoreReferenceState(anchor.State);
        _decodeIndex = anchor.DecodeIndex;
        _emittedInitialReference = anchor.EmittedInitialReference;
        _heldReferenceFrameIndex = anchor.HeldReferenceFrameIndex;
        _emissionOrdinal = anchor.NextEmissionOrdinal;
        _heldBgraStale = _heldReferenceFrameIndex >= 0;
    }

    /// <summary>Resets prediction and restarts an existing random-access source at a verified safe intra frame.</summary>
    /// <param name="containerPosition">Verified safe decode-order position.</param>
    private void RestartAtIntraFrame(int containerPosition)
    {
        _decoder.Reset();
        _decodeIndex = containerPosition;
        _emittedInitialReference = false;
        _heldReferenceFrameIndex = -1;
        _emissionOrdinal = containerPosition;
        _heldBgraStale = false;
    }

    /// <summary>
    ///     Largest safe intra-frame container position at or below the target,
    ///     or -1. Later intra frames immediately followed by B-frames are unsafe.
    /// </summary>
    /// <param name="target">The desired presentation position.</param>
    /// <param name="cancellationToken">Cancels metadata indexing and searching.</param>
    private int FindIntraAtOrBelow(int target, CancellationToken cancellationToken)
    {
        if (_anchors == null)
        {
            return -1;
        }

        _intraFramePositions ??= BuildIntraFrameIndex(cancellationToken);
        var best = -1;
        foreach (var position in _intraFramePositions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (position > target)
            {
                break;
            }

            best = position;
        }

        return best;
    }

    /// <summary>Indexes safe intra starts using the complete header census without loading compressed frames.</summary>
    /// <param name="cancellationToken">Cancels between metadata entries without publishing a partial index.</param>
    /// <returns>Increasing decode indices with the original B-frame safety rules.</returns>
    private int[] BuildIntraFrameIndex(CancellationToken cancellationToken)
    {
        var getSeekInfo = _getSeekInfo ?? throw new InvalidOperationException("VID1 seek metadata is unavailable.");
        var positions = new List<int>();
        var hasReference = false;
        for (var i = 0; i < _frameCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = getSeekInfo(i);
            if (frame is { PreambleClass: 0, IsPartial: false, HasCodedPayload: true })
            {
                var followedByBFrame = i + 1 < _frameCount &&
                                       getSeekInfo(i + 1).PreambleClass == 2;
                if (!hasReference || !followedByBFrame)
                {
                    positions.Add(i);
                }
            }

            if (frame.PreambleClass != 2)
            {
                hasReference = true;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return [.. positions];
    }

    /// <summary>Restores a held presentation image from reference planes after plane-only seeking.</summary>
    private void RegenerateHeldBgraIfStale()
    {
        if (!_heldBgraStale)
        {
            return;
        }

        _heldBgraStale = false;
        if (_heldReferenceFrameIndex < 0)
        {
            return;
        }

        EnsureHeldReferenceBuffer();
        _decoder.ConvertReferencePlanesToBgra(_heldReferenceBuffer);
    }

    /// <summary>Lazily allocates storage for one held BGRA reference frame.</summary>
    private void EnsureHeldReferenceBuffer()
    {
        _heldReferenceBuffer ??= new byte[_frameByteLength];
    }

    /// <summary>Lazily allocates one reusable BGRA decode buffer.</summary>
    private void EnsureScratchBuffer()
    {
        _scratchBuffer ??= new byte[_frameByteLength];
    }

    /// <summary>Transfers the existing held image buffer to the caller and releases its provider reference.</summary>
    /// <returns>The previously retained BGRA buffer.</returns>
    /// <exception cref="InvalidOperationException">No held buffer exists.</exception>
    private byte[] TakeHeldReferenceBuffer()
    {
        var buffer = _heldReferenceBuffer;
        _heldReferenceBuffer = null;
        return buffer ?? throw new InvalidOperationException("Held reference buffer was not available.");
    }
}
