namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>
///     Native C# decoder for THAW GameCube VID1 (Factor 5 f5vid) video.
///     Ports Factor 5's <c>M4Decoder</c> pipeline — see
///     <c>docs/formats/vid1-decoder-provenance.md</c> — with some
///     first-pass simplifications listed in the plan. Produces RGB24 frames
///     that can be piped to ffmpeg or rendered via WinUI <c>WriteableBitmap</c>.
/// </summary>
public sealed class Vid1Decoder
{
    private const int RecoveryLookaheadMacroblocks = 8;
    private const int MaxRecoveriesPerFrame = 256;

    // MPEG-4 intra_dc_vlc_thr table (ISO/IEC 14496-2 Table 6-21)
    // Maps IntraDcThresholdIndex (0-7) to quantiser_scale threshold.
    // When QP < threshold, DC is pre-decoded via separate VLC; otherwise
    // DC is embedded in the AC coefficient stream at index 0.
    private static readonly int[] IntraDcThresholdTable = [32, 13, 15, 17, 19, 21, 23, 1];

    private static readonly (int VlcDelta, int FlagDelta)[] RecoveryCandidates =
    [
        (-1, 0),
        (-2, 0),
        (-3, 0),
        (1, 0),
        (2, 0),
        (3, 0),
        (4, 0),
        (0, -1),
        (0, 1),
        (0, -2),
        (0, 2),
        (0, -3),
        (0, 3),
        (0, -4),
        (0, 4),
        (-1, -1),
        (-1, 1),
        (1, -1),
        (1, 1),
        (-2, -1),
        (-2, 1),
        (2, -1),
        (2, 1),
        (-1, -2),
        (-1, 2),
        (1, -2),
        (1, 2)
    ];

    private readonly int _width;
    private readonly int _height;
    private readonly Vid1FrameContext _context;
    private readonly byte[] _defaultInterMatrix;
    private readonly byte[] _defaultIntraMatrix;
    private readonly FrameDecodeSnapshot _recoverySnapshot;

    /// <summary>Creates decoder state for the validated dimensions of an existing container.</summary>
    /// <param name="container">The parsed video's dimensions; compressed frames are not retained by this decoder.</param>
    /// <exception cref="ArgumentNullException">The container is null.</exception>
    public Vid1Decoder(Vid1VideoFile container)
        : this(container?.Width ?? throw new ArgumentNullException(nameof(container)), container.Height)
    {
    }

    /// <summary>Creates the same decoder state for a streaming caller that has already admitted its dimensions.</summary>
    /// <param name="width">Validated positive coded width.</param>
    /// <param name="height">Validated positive coded height.</param>
    /// <param name="options">Fixed decoder settings, or null to retain the existing environment read points.</param>
    internal Vid1Decoder(int width, int height, Vid1DecoderOptions? options = null)
    {
        _width = width;
        _height = height;

        _defaultIntraMatrix = BuildDefaultIntraMatrix();
        _defaultInterMatrix = BuildDefaultInterMatrix();

        _context = new Vid1FrameContext(width, height, _defaultIntraMatrix, _defaultInterMatrix, options);
        _recoverySnapshot = new FrameDecodeSnapshot(RecoveryLookaheadMacroblocks);
        Reset();
    }

    public int Width => _width;

    public int Height => _height;

    internal Vid1FrameDecodeStats LastFrameStats { get; private set; }

    /// <summary>
    ///     Forget any accumulated reference frame; the next DecodeFrame call
    ///     is treated as the first frame (useful for seeking to an I-frame).
    /// </summary>
    // MPEG-4 §7.8 S-VOP: before the sprite is established, the reference planes
    // are initialized to neutral gray (Y=128, Cb=128, Cr=128) — not zero. For
    // THAW GC's intro.vid (100% S-VOP, no explicit sprite I-VOP), this gives
    // GMC-warped skipped MBs a neutral starting point instead of green/black.
    public void Reset()
    {
        Array.Fill(_context.ReferenceY, (byte)128);
        Array.Fill(_context.ReferenceCb, (byte)128);
        Array.Fill(_context.ReferenceCr, (byte)128);
        Array.Fill(_context.PreviousReferenceY, (byte)128);
        Array.Fill(_context.PreviousReferenceCb, (byte)128);
        Array.Fill(_context.PreviousReferenceCr, (byte)128);
        Array.Clear(_context.ReferenceMbState);
        Array.Clear(_context.PreviousReferenceMbState);
        _context.PreviousReferenceStateWord = 0;
        _context.ReferenceStateWord = 0;
    }

    public Vid1DecodedFrame DecodeFrame(Vid1VideoFrame frame)
    {
        DecodeFrameToPlanes(frame);
        var rgb = new byte[Width * Height * 3];
        Vid1YuvToRgb.ConvertToRgb(_context.OutputY, _context.OutputCb, _context.OutputCr, Width, Height, rgb);
        return new Vid1DecodedFrame(frame.Index, Width, Height, rgb);
    }

    /// <summary>Decodes into caller-owned BGRA storage with optional cancellation between macroblocks.</summary>
    /// <param name="frame">Compressed frame using the current reference state.</param>
    /// <param name="destination">Storage for Width times Height straight BGRA pixels.</param>
    /// <param name="cancellationToken">Cancels decoding; a canceled decoder must be reset or discarded.</param>
    internal void DecodeFrameToBgra(Vid1VideoFrame frame, Span<byte> destination, CancellationToken cancellationToken = default)
    {
        DecodeFrameToPlanes(frame, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Vid1YuvToRgb.ConvertToBgra(_context.OutputY, _context.OutputCb, _context.OutputCr, Width, Height, destination);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Decodes into caller-owned RGB storage with cancellation between macroblocks.</summary>
    /// <param name="frame">Compressed frame using the current reference state.</param>
    /// <param name="destination">Storage for Width times Height tightly packed RGB pixels.</param>
    /// <param name="cancellationToken">Cancels decoding; an interrupted decoder must be reset or discarded.</param>
    internal void DecodeFrameToRgb(Vid1VideoFrame frame, Span<byte> destination,
        CancellationToken cancellationToken = default)
    {
        DecodeFrameToPlanes(frame, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Vid1YuvToRgb.ConvertToRgb(_context.OutputY, _context.OutputCb, _context.OutputCr, Width, Height, destination);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    ///     Decode without the YUV→BGRA conversion — used by seek fast-forwards,
    ///     where the pixels are discarded and only the reference state matters.
    /// </summary>
    /// <param name="frame">The exact compressed frame and inherited header metadata.</param>
    /// <param name="cancellationToken">Cancels replay between macroblocks; the caller resets interrupted reference state.</param>
    internal void DecodeFrameToPlanesOnly(Vid1VideoFrame frame, CancellationToken cancellationToken = default)
    {
        DecodeFrameToPlanes(frame, cancellationToken);
    }

    /// <summary>Seek-anchor capture/restore of the cross-frame prediction state.</summary>
    internal Vid1ReferenceSnapshot CaptureReferenceState()
    {
        return _context.CaptureReferenceState();
    }

    internal void RestoreReferenceState(Vid1ReferenceSnapshot snapshot)
    {
        _context.RestoreReferenceState(snapshot);
    }

    /// <summary>
    ///     Rebuilds the BGRA image of the current reference frame. Valid
    ///     whenever the last promoted frame is the one being presented (the
    ///     presentation provider's held frame is always the last promoted
    ///     reference — B-frames never promote).
    /// </summary>
    internal void ConvertReferencePlanesToBgra(Span<byte> destination)
    {
        Vid1YuvToRgb.ConvertToBgra(_context.ReferenceY, _context.ReferenceCb, _context.ReferenceCr, Width, Height,
            destination);
    }

    /// <summary>Updates decoded planes and references, retaining existing recovery and fallback behavior.</summary>
    /// <param name="frame">The next compressed frame.</param>
    /// <param name="cancellationToken">Cancels at macroblock boundaries; each recovery probe remains bounded.</param>
    private void DecodeFrameToPlanes(Vid1VideoFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        // Reset output planes to neutral YUV so that macroblocks the decoder
        // bails on fall back to mid-gray rather than black or green.
        Array.Fill(_context.OutputY, (byte)128);
        Array.Fill(_context.OutputCb, (byte)128);
        Array.Fill(_context.OutputCr, (byte)128);

        var mbCols = (Width + 15) / 16;
        var mbRows = (Height + 15) / 16;
        var totalMacroblocks = mbCols * mbRows;

        if (frame.IsPartial || frame.CodedPayload.Length == 0)
        {
            LastFrameStats = new Vid1FrameDecodeStats(
                frame.Index,
                frame.PreambleClass,
                0,
                0,
                0,
                0,
                totalMacroblocks,
                0,
                0,
                0,
                0,
                0,
                0,
                0);
            return;
        }

        // The validated decoder reads macroblock controls and VLC tokens from the
        // payload after its header. Alternative reader layouts remain diagnostic
        // until their decoding scores match.
        var readerMode = _context.Options?.ReaderMode ?? Environment.GetEnvironmentVariable("VID1_READER_MODE");
        var skipFlagBitOffset = true;
        byte[]? legacyHeaderPayload = null;

        byte[] GetLegacyHeaderPayload()
        {
            return legacyHeaderPayload ??= frame.Bitstream.Length > 8
                ? frame.Bitstream.AsSpan(8).ToArray()
                : frame.CodedPayload;
        }

        var vlcReader = readerMode switch
        {
            "bitstream" => new Vid1BitReader(frame.Bitstream),
            "header" or "legacy-header" or "header-split" => new Vid1BitReader(GetLegacyHeaderPayload()),
            _ => new Vid1BitReader(frame.CodedPayload)
        };
        var flagReader = readerMode switch
        {
            null or "" => vlcReader,
            "coded-flags" => new Vid1BitReader(frame.CodedPayload),
            "shared-coded" => vlcReader,
            "split-no-flagskip" => new Vid1BitReader(frame.Bitstream),
            "bitstream" => new Vid1BitReader(frame.Bitstream),
            "header" or "legacy-header" => new Vid1BitReader(GetLegacyHeaderPayload()),
            _ => new Vid1BitReader(frame.Bitstream)
        };
        if (string.Equals(readerMode, "split-no-flagskip", StringComparison.OrdinalIgnoreCase))
        {
            skipFlagBitOffset = false;
        }

        if (!ReferenceEquals(vlcReader, flagReader) && skipFlagBitOffset && frame.FlagBitOffset > 0)
        {
            flagReader.SkipBits(frame.FlagBitOffset);
        }

        _context.CurrentQuantizer = frame.Quantizer;
        _context.ForwardFCode = Math.Max(frame.ForwardCode ?? 1, 1);
        _context.GmcEnabled = frame.PreambleClass == 3;
        _context.SubpixelRoundingBias = GetRoundingBias(frame);
        _context.IntraDcThreshold = IntraDcThresholdTable[Math.Clamp(frame.IntraDcThresholdIndex, 0, 7)];
        _context.UseIntraDequant = frame.UsesCustomQuantMatrices;
        // Keep matrix capture conservative: when quant_type is set but custom
        // payload parsing is still incomplete, fall back to the DOL defaults.
        _context.IntraMatrix = frame.CustomIntraMatrix ?? _defaultIntraMatrix;
        _context.InterMatrix = frame.CustomInterMatrix ?? _defaultInterMatrix;
        Vid1SpriteWarp.ApplyFrame(_context, frame);
        // Reset per-MB prediction state at frame boundary so neighbors
        // from the previous frame don't leak into this frame's predictions.
        _context.ClearMbState();

        var mbOk = 0;
        var mbFail = 0;
        var implicitSkips = 0;
        var recoveryCount = 0;
        var unsupportedClass2Branches = 0;
        var class2FieldOrGmcBranches = 0;
        var intraMacroblocks = 0;
        var motionMacroblocks = 0;
        var fourMotionMacroblocks = 0;
        var fieldPredictionMacroblocks = 0;
        var spriteWarpMacroblocks = 0;
        if (frame.PreambleClass == 2)
        {
            var stats = Vid1BFrameDecoder.DecodeFrame(frame, vlcReader, flagReader, _context, cancellationToken);
            mbOk = stats.DecodedMacroblocks;
            implicitSkips = stats.FallbackMacroblocks;
            unsupportedClass2Branches = stats.UnsupportedBranches;
            class2FieldOrGmcBranches = stats.FieldOrGmcBranches;
        }
        else
        {
            for (var mbIndex = 0; mbIndex < totalMacroblocks;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mbX = mbIndex % mbCols;
                var mbY = mbIndex / mbCols;
                CaptureSnapshot(mbIndex, totalMacroblocks, vlcReader, flagReader);

                try
                {
                    DecodeMacroblock(
                        frame,
                        vlcReader,
                        flagReader,
                        mbX,
                        mbY,
                        true,
                        ref intraMacroblocks,
                        ref motionMacroblocks,
                        ref fourMotionMacroblocks,
                        ref fieldPredictionMacroblocks,
                        ref spriteWarpMacroblocks);
                    mbOk++;
                    mbIndex++;
                }
                catch (EndOfStreamException)
                {
                    if (ShouldTreatEndOfStreamAsImplicitSkips(frame))
                    {
                        implicitSkips += CopyRemainingMacroblocksFromReference(mbIndex, totalMacroblocks, mbCols);
                        mbOk = totalMacroblocks;
                    }

                    break;
                }
                catch (InvalidDataException ex)
                {
                    if (recoveryCount < MaxRecoveriesPerFrame &&
                        TryRecoverMacroblocks(
                            frame,
                            mbIndex,
                            mbCols,
                            totalMacroblocks,
                            vlcReader,
                            flagReader,
                            out var recoveredCount,
                            out var vlcDelta,
                            out var flagDelta))
                    {
                        recoveryCount++;
                        mbOk += recoveredCount;
                        mbIndex += recoveredCount;
                        if (ShouldLogFrame(frame.Index) && recoveryCount <= 8)
                        {
                            Console.Error.WriteLine(
                                $"  RECOVER MB({mbX},{mbY}) count={recoveredCount} vlcDelta={vlcDelta:+#;-#;0} flagDelta={flagDelta:+#;-#;0} vlc@{vlcReader.BitPosition} flag@{flagReader.BitPosition}");
                        }

                        continue;
                    }

                    RestoreSnapshot(vlcReader, flagReader);
                    mbFail++;
                    if (ShouldLogFrame(frame.Index) && mbFail <= 5)
                    {
                        Console.Error.WriteLine(
                            $"  FAIL MB({mbX},{mbY}) #{mbOk + mbFail}: {ex.Message} vlc@{vlcReader.BitPosition} flag@{flagReader.BitPosition}");
                    }

                    try
                    {
                        vlcReader.SkipBits(1);
                    }
                    catch (EndOfStreamException)
                    {
                        if (ShouldTreatEndOfStreamAsImplicitSkips(frame))
                        {
                            implicitSkips +=
                                CopyRemainingMacroblocksFromReference(mbIndex + 1, totalMacroblocks, mbCols);
                            mbOk = Math.Max(mbOk, totalMacroblocks - mbFail);
                        }

                        break;
                    }

                    mbIndex++;
                }
            }
        }

        LastFrameStats = new Vid1FrameDecodeStats(
            frame.Index,
            frame.PreambleClass,
            mbOk,
            mbFail,
            implicitSkips,
            recoveryCount,
            totalMacroblocks,
            unsupportedClass2Branches,
            class2FieldOrGmcBranches,
            intraMacroblocks,
            motionMacroblocks,
            fourMotionMacroblocks,
            fieldPredictionMacroblocks,
            spriteWarpMacroblocks);

        if (ShouldLogFrame(frame.Index))
        {
            Console.Error.WriteLine(
                $"Vid1Decoder frame {frame.Index}: {mbOk} ok, {mbFail} fail, implicitSkips={implicitSkips}, recoveries={recoveryCount}, total={totalMacroblocks}, vlc@{vlcReader.BitPosition}/{frame.CodedPayload.Length * 8}, flag@{flagReader.BitPosition}/{frame.Bitstream.Length * 8}");
        }

        if (ShouldPromoteOutputToReference(frame))
        {
            _context.PromoteOutputToReference(frame.CurrentFrameStateWord);
        }
    }

    private void DecodeMacroblock(
        Vid1VideoFrame frame,
        Vid1BitReader vlcReader,
        Vid1BitReader flagReader,
        int mbX,
        int mbY,
        bool collectStats,
        ref int intraMacroblocks,
        ref int motionMacroblocks,
        ref int fourMotionMacroblocks,
        ref int fieldPredictionMacroblocks,
        ref int spriteWarpMacroblocks)
    {
        var control = frame.PreambleClass switch
        {
            0 => Vid1ControlPrefix.Probe998F8(vlcReader, flagReader, _context.CurrentQuantizer),
            1 => Vid1ControlPrefix.Probe99A38(vlcReader, flagReader, _context.CurrentQuantizer, 0, false),
            3 => Vid1ControlPrefix.Probe99A38(
                vlcReader,
                flagReader,
                _context.CurrentQuantizer,
                1,
                (frame.SpritePointCount ?? 0) > 0),
            // Unknown preamble classes retain the last known class-1 style
            // probe instead of silently rerouting through the old gate bit.
            _ => Vid1ControlPrefix.Probe99A38(vlcReader, flagReader, _context.CurrentQuantizer, 0, false)
        };

        if (collectStats)
        {
            AccumulateControlStats(
                control,
                ref intraMacroblocks,
                ref motionMacroblocks,
                ref fourMotionMacroblocks,
                ref fieldPredictionMacroblocks,
                ref spriteWarpMacroblocks);
        }

        Vid1MacroblockDecoder.Decode(vlcReader, flagReader, control, _context, mbX, mbY);
    }

    private static void AccumulateControlStats(
        Vid1ControlProbe control,
        ref int intraMacroblocks,
        ref int motionMacroblocks,
        ref int fourMotionMacroblocks,
        ref int fieldPredictionMacroblocks,
        ref int spriteWarpMacroblocks)
    {
        switch (control.Stage)
        {
            case Vid1ControlStage.A878:
                intraMacroblocks++;
                break;
            case Vid1ControlStage.Motion:
                motionMacroblocks++;
                if (control.MacroblockType == 2)
                {
                    fourMotionMacroblocks++;
                }

                if ((control.BlockFlags & 0x08) != 0)
                {
                    fieldPredictionMacroblocks++;
                }

                break;
            case Vid1ControlStage.SpriteWarp:
                spriteWarpMacroblocks++;
                break;
        }
    }

    private bool TryRecoverMacroblocks(
        Vid1VideoFrame frame,
        int macroblockIndex,
        int mbCols,
        int totalMacroblocks,
        Vid1BitReader vlcReader,
        Vid1BitReader flagReader,
        out int recoveredCount,
        out int bestVlcDelta,
        out int bestFlagDelta)
    {
        recoveredCount = 0;
        bestVlcDelta = 0;
        bestFlagDelta = 0;
        var bestCost = int.MaxValue;

        foreach (var candidate in EnumerateRecoveryCandidates())
        {
            RestoreSnapshot(vlcReader, flagReader);
            if (!TryApplyReaderDelta(vlcReader, flagReader, candidate.VlcDelta, candidate.FlagDelta))
            {
                continue;
            }

            var successCount = SimulateMacroblockRun(
                frame,
                macroblockIndex,
                mbCols,
                totalMacroblocks,
                vlcReader,
                flagReader,
                RecoveryLookaheadMacroblocks);

            var candidateCost = Math.Abs(candidate.VlcDelta) + Math.Abs(candidate.FlagDelta);
            if (successCount <= 0)
            {
                continue;
            }

            if (successCount > recoveredCount || (successCount == recoveredCount && candidateCost < bestCost))
            {
                recoveredCount = successCount;
                bestVlcDelta = candidate.VlcDelta;
                bestFlagDelta = candidate.FlagDelta;
                bestCost = candidateCost;
            }
        }

        if (recoveredCount < 2)
        {
            RestoreSnapshot(vlcReader, flagReader);
            recoveredCount = 0;
            bestVlcDelta = 0;
            bestFlagDelta = 0;
            return false;
        }

        RestoreSnapshot(vlcReader, flagReader);
        if (!TryApplyReaderDelta(vlcReader, flagReader, bestVlcDelta, bestFlagDelta))
        {
            RestoreSnapshot(vlcReader, flagReader);
            recoveredCount = 0;
            bestVlcDelta = 0;
            bestFlagDelta = 0;
            return false;
        }

        var appliedCount = SimulateMacroblockRun(
            frame,
            macroblockIndex,
            mbCols,
            totalMacroblocks,
            vlcReader,
            flagReader,
            recoveredCount);

        if (appliedCount != recoveredCount)
        {
            RestoreSnapshot(vlcReader, flagReader);
            recoveredCount = 0;
            bestVlcDelta = 0;
            bestFlagDelta = 0;
            return false;
        }

        return true;
    }

    private int SimulateMacroblockRun(
        Vid1VideoFrame frame,
        int macroblockIndex,
        int mbCols,
        int totalMacroblocks,
        Vid1BitReader vlcReader,
        Vid1BitReader flagReader,
        int maxMacroblocks)
    {
        var successCount = 0;
        var limit = Math.Min(totalMacroblocks, macroblockIndex + maxMacroblocks);

        for (var index = macroblockIndex; index < limit; index++)
        {
            try
            {
                var intraMacroblocks = 0;
                var motionMacroblocks = 0;
                var fourMotionMacroblocks = 0;
                var fieldPredictionMacroblocks = 0;
                var spriteWarpMacroblocks = 0;
                DecodeMacroblock(
                    frame,
                    vlcReader,
                    flagReader,
                    index % mbCols,
                    index / mbCols,
                    false,
                    ref intraMacroblocks,
                    ref motionMacroblocks,
                    ref fourMotionMacroblocks,
                    ref fieldPredictionMacroblocks,
                    ref spriteWarpMacroblocks);
                successCount++;
            }
            catch (InvalidDataException)
            {
                break;
            }
            catch (EndOfStreamException)
            {
                break;
            }
        }

        return successCount;
    }

    private void CaptureSnapshot(
        int macroblockIndex,
        int totalMacroblocks,
        Vid1BitReader vlcReader,
        Vid1BitReader flagReader)
    {
        _recoverySnapshot.Capture(_context, macroblockIndex, totalMacroblocks, vlcReader, flagReader);
    }

    private void RestoreSnapshot(Vid1BitReader vlcReader, Vid1BitReader flagReader)
    {
        _recoverySnapshot.Restore(_context, vlcReader, flagReader);
    }

    private static bool TryApplyReaderDelta(Vid1BitReader vlcReader, Vid1BitReader flagReader, int vlcDelta,
        int flagDelta)
    {
        if (ReferenceEquals(vlcReader, flagReader))
        {
            var combinedDelta = vlcDelta + flagDelta;
            if (vlcReader.BitPosition + combinedDelta < 0)
            {
                return false;
            }

            vlcReader.SetBitPosition(vlcReader.BitPosition + combinedDelta);
            return true;
        }

        if (vlcReader.BitPosition + vlcDelta < 0 || flagReader.BitPosition + flagDelta < 0)
        {
            return false;
        }

        vlcReader.SetBitPosition(vlcReader.BitPosition + vlcDelta);
        flagReader.SetBitPosition(flagReader.BitPosition + flagDelta);
        return true;
    }

    private static ReadOnlySpan<(int VlcDelta, int FlagDelta)> EnumerateRecoveryCandidates()
    {
        return RecoveryCandidates;
    }

    private int CopyRemainingMacroblocksFromReference(int startMacroblock, int totalMacroblocks, int mbCols)
    {
        var copied = 0;
        for (var index = Math.Clamp(startMacroblock, 0, totalMacroblocks); index < totalMacroblocks; index++)
        {
            Vid1MacroblockDecoder.CopyMacroblockFromReference(_context, index % mbCols, index / mbCols);
            copied++;
        }

        return copied;
    }

    private static bool ShouldTreatEndOfStreamAsImplicitSkips(Vid1VideoFrame frame)
    {
        return !frame.IsPartial && frame.PreambleClass != 0;
    }

    private static bool ShouldPromoteOutputToReference(Vid1VideoFrame frame)
    // FUN_8029978C routes class-2 frames through the B-frame display path
    // without making that output the future prediction reference.
    {
        return frame.PreambleClass != 2;
    }

    /// <summary>Resolves an explicit fixed bias or the frame-derived automatic bias, preserving legacy reads when unset.</summary>
    /// <param name="frame">The current frame's caller-gate state.</param><returns>A zero-or-one subpixel bias.</returns>
    private int GetRoundingBias(Vid1VideoFrame frame)
    {
        if (_context.Options is { } options)
            return options.RoundingBias ?? (frame.HasSpecialCallerGate ? 1 : 0);
        var overrideValue = Environment.GetEnvironmentVariable("VID1_ROUNDING_BIAS");
        if (int.TryParse(overrideValue, out var bias))
        {
            return bias & 1;
        }

        return frame.HasSpecialCallerGate ? 1 : 0;
    }

    /// <summary>Uses the fixed diagnostic limit when provided, otherwise the existing per-call environment limit.</summary>
    /// <param name="frameIndex">The current decode index.</param><returns>Whether its diagnostic messages are enabled.</returns>
    private bool ShouldLogFrame(int frameIndex)
    {
        if (_context.Options is { } options) return frameIndex < options.LogFramesLimit;
        var value = Environment.GetEnvironmentVariable("VID1_LOG_FRAMES");
        if (int.TryParse(value, out var frameLimit))
        {
            return frameIndex < frameLimit;
        }

        return false;
    }

    // MPEG-4 default intra quant matrix (ISO/IEC 14496-2 Annex A)
    private static byte[] BuildDefaultIntraMatrix()
    {
        return
        [
            8, 17, 18, 19, 21, 23, 25, 27,
            17, 18, 19, 21, 23, 25, 27, 28,
            20, 21, 22, 23, 24, 26, 28, 30,
            21, 22, 23, 24, 26, 28, 30, 32,
            22, 23, 24, 26, 28, 30, 32, 35,
            23, 24, 26, 28, 30, 32, 35, 38,
            25, 26, 28, 30, 32, 35, 38, 41,
            27, 28, 30, 32, 35, 38, 41, 45
        ];
    }

    // MPEG-4 default inter quant matrix (all 16s — flat scaling)
    private static byte[] BuildDefaultInterMatrix()
    {
        var matrix = new byte[64];
        Array.Fill(matrix, (byte)16);
        return matrix;
    }

    private sealed class FrameDecodeSnapshot(int maxMacroblocks)
    {
        private int _count;
        private int _flagBitPosition;
        private int _macroblockIndex;
        private int _vlcBitPosition;

        private int CurrentQuantizer { get; set; }

        public void Capture(
            Vid1FrameContext context,
            int macroblockIndex,
            int totalMacroblocks,
            Vid1BitReader vlcReader,
            Vid1BitReader flagReader)
        {
            _macroblockIndex = macroblockIndex;
            _count = Math.Min(maxMacroblocks, Math.Max(0, totalMacroblocks - macroblockIndex));
            CurrentQuantizer = context.CurrentQuantizer;
            _vlcBitPosition = vlcReader.BitPosition;
            _flagBitPosition = flagReader.BitPosition;
        }

        public void Restore(Vid1FrameContext context, Vid1BitReader vlcReader, Vid1BitReader flagReader)
        {
            ResetPendingMacroblocks(context, _macroblockIndex, _count);
            context.CurrentQuantizer = CurrentQuantizer;
            vlcReader.SetBitPosition(_vlcBitPosition);
            flagReader.SetBitPosition(_flagBitPosition);
        }

        private static void ResetPendingMacroblocks(
            Vid1FrameContext context,
            int macroblockIndex,
            int count)
        {
            if (count <= 0)
            {
                return;
            }

            // Recovery bookmarks the current MB before it is decoded, so the
            // lookahead window is still in its untouched frame-default state:
            // gray output planes and zeroed MB metadata. Restoring that default
            // state is much cheaper than snapshotting every future MB on the
            // clean fast path where recovery is never used.
            context.MbState
                .AsSpan(
                    macroblockIndex * Vid1FrameContext.MbStateStride,
                    count * Vid1FrameContext.MbStateStride)
                .Clear();

            ResetPlaneBlocks(
                context.OutputY,
                context.Width,
                context.Height,
                context.MbCols,
                macroblockIndex,
                count,
                16);
            ResetPlaneBlocks(
                context.OutputCb,
                context.ChromaWidth,
                context.ChromaHeight,
                context.MbCols,
                macroblockIndex,
                count,
                8);
            ResetPlaneBlocks(
                context.OutputCr,
                context.ChromaWidth,
                context.ChromaHeight,
                context.MbCols,
                macroblockIndex,
                count,
                8);
        }

        private static void ResetPlaneBlocks(
            byte[] plane,
            int planeWidth,
            int planeHeight,
            int mbCols,
            int startMacroblockIndex,
            int count,
            int blockSize,
            byte fillValue = 128)
        {
            for (var i = 0; i < count; i++)
            {
                var macroblockIndex = startMacroblockIndex + i;
                var blockX = macroblockIndex % mbCols * blockSize;
                var blockY = macroblockIndex / mbCols * blockSize;
                var copyWidth = Math.Min(blockSize, Math.Max(0, planeWidth - blockX));
                var copyHeight = Math.Min(blockSize, Math.Max(0, planeHeight - blockY));
                for (var row = 0; row < copyHeight; row++)
                {
                    plane.AsSpan((blockY + row) * planeWidth + blockX, copyWidth).Fill(fillValue);
                }
            }
        }
    }
}
