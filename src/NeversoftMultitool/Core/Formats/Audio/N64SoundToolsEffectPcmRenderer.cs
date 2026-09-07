namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Resolves the directly-started Sound Tools 3.14 effect control timeline
///     which is independent of the stored PCM payload. The CLI reaches this
///     only after the enclosing NTSC ROM boot has passed its exact hash gate.
/// </summary>
public static class N64SoundToolsEffectControlTimelineResolver
{
    public const string ResolutionBasis =
        "soundTools314NtscPlayerAndNMicroControlTimelineAtNormalizedStartPhase";
    public const string SoundTools314IsoSha256 =
        "FC75FCBABC5EA146CAE6AC05286E2C1F2E27F8417035F923B16BE3FA058B0190";
    public const string PlayerSourceSha256 =
        "F3E3416B265E10D5ED178F3BAD2C4ECF7A59AA775D1F33288FA22F2D90C5F371";
    public const string PlayerCommandsSourceSha256 =
        "D9D694D288749ECC1E361FAE46226FA6A5B8A964CBFD153B638E61EE84B855AA";
    public const string NaudioEnvelopeSourceSha256 =
        "6BB1CF80247C5F963EDA2EB1F9A12ED6E4503016FA9E979814247491EBB74D6C";
    public const string NaudioMakefileSha256 =
        "CEF5B9E98F3A120EB8360A985A53E12E78EBE5F57A24CCB1181F7D30BC8C482D";

    public const int VideoRefreshHz = 60;
    public const int PlayerClockUnitsPerTick = 256;
    public const int PlayerTicksPerSecondNumerator = 96;
    public const int ChannelTempoFixed =
        PlayerTicksPerSecondNumerator * PlayerClockUnitsPerTick / VideoRefreshHz;
    public const int FrameMicroseconds = 1_000_000 / VideoRefreshHz;
    public const int NaudioMicroframeSampleCount = 184;
    public const int DefaultVelocity = 127;
    public const int DefaultEffectScale = 128;
    public const int DefaultEffectMasterVolume = 0x7FFF;

    private const int MaximumEnvelopeCallbacks = 1_000_000;

    // Verbatim signed-16 values from the pinned Sound Tools 3.14 n_env.c
    // equal-power table. Keeping the source constants avoids relying on
    // platform floating-point implementations to reproduce their rounding.
    private static readonly int[] EqualPowerGains =
    [
        32767, 32764, 32757, 32744, 32727, 32704,
        32677, 32644, 32607, 32564, 32517, 32464,
        32407, 32344, 32277, 32205, 32127, 32045,
        31958, 31866, 31770, 31668, 31561, 31450,
        31334, 31213, 31087, 30957, 30822, 30682,
        30537, 30388, 30234, 30075, 29912, 29744,
        29572, 29395, 29214, 29028, 28838, 28643,
        28444, 28241, 28033, 27821, 27605, 27385,
        27160, 26931, 26698, 26461, 26220, 25975,
        25726, 25473, 25216, 24956, 24691, 24423,
        24151, 23875, 23596, 23313, 23026, 22736,
        22442, 22145, 21845, 21541, 21234, 20924,
        20610, 20294, 19974, 19651, 19325, 18997,
        18665, 18331, 17993, 17653, 17310, 16965,
        16617, 16266, 15913, 15558, 15200, 14840,
        14477, 14113, 13746, 13377, 13006, 12633,
        12258, 11881, 11503, 11122, 10740, 10357,
        9971, 9584, 9196, 8806, 8415, 8023,
        7630, 7235, 6839, 6442, 6044, 5646,
        5246, 4845, 4444, 4042, 3640, 3237,
        2833, 2429, 2025, 1620, 1216, 810,
        405, 0
    ];

    public static N64SoundToolsEffectControlTimeline Resolve(
        N64SoundToolsFxInitialEvent initialEvent,
        N64SoundToolsFxContinuation continuation,
        uint mixerOutputRateHz,
        byte effectScale = DefaultEffectScale)
    {
        ArgumentNullException.ThrowIfNull(initialEvent);
        ArgumentNullException.ThrowIfNull(continuation);
        ArgumentOutOfRangeException.ThrowIfZero(mixerOutputRateHz);
        if (initialEvent.NoteKind != N64SoundToolsFxInitialEventResolver.NoteKind)
            throw new InvalidDataException("a Sound Tools effect control timeline requires a playable note");

        var envelope = initialEvent.Envelope;

        var callbackStep = TimeToSamplesNoRound(FrameMicroseconds, mixerOutputRateHz);
        var rampSamples = RoundToMicroframe(
            TimeToSamplesRoundedDownTo16(FrameMicroseconds, mixerOutputRateHz));
        if (callbackStep <= 0 || rampSamples <= 0)
            throw new InvalidDataException("Sound Tools mixer rate produces an empty control interval");

        int? activeCallbackCount = initialEvent.LengthMode switch
        {
            N64SoundToolsFxInitialEventResolver.FiniteLengthMode => checked((int)(
                (long)initialEvent.LengthRaw * PlayerClockUnitsPerTick / ChannelTempoFixed)),
            N64SoundToolsFxInitialEventResolver.IndefiniteLengthMode => null,
            _ => throw new InvalidDataException(
                $"unsupported Sound Tools initial-event length mode {initialEvent.LengthMode}")
        };

        var isInfiniteRepeat = continuation.Classification ==
            N64SoundToolsFxContinuationResolver.InfiniteRepeatClassification;
        if (isInfiniteRepeat && activeCallbackCount == null)
        {
            throw new InvalidDataException(
                "an indefinite note inside the classified BFX repeat cannot reach its loop terminator");
        }

        var updates = new List<N64SoundToolsEffectControlUpdate>();
        var state = EnvelopeState.Create(envelope);
        uint previousLogicalVolume = ushort.MaxValue;
        var callbackLimit = activeCallbackCount ?? MaximumEnvelopeCallbacks;
        int? settledCallbackOffset = null;

        for (var callbackOffset = 0; callbackOffset < callbackLimit; callbackOffset++)
        {
            var channelFrame = checked((callbackOffset + 1) * ChannelTempoFixed);
            state.Process(channelFrame, envelope);
            var logicalVolume = CalculateLogicalVolume(
                initialEvent.VolumeOperandRaw,
                state.CurrentVolume,
                effectScale);
            if (logicalVolume != previousLogicalVolume)
            {
                var mixerSampleOffset = EffectiveMixerSampleOffset(
                    callbackOffset, callbackStep);
                var startLeftGain = 1;
                var startRightGain = 1;
                if (updates.Count != 0)
                {
                    var previous = updates[^1];
                    var elapsed = mixerSampleOffset - previous.MixerSampleOffset;
                    startLeftGain = Math.Max(1, EstimateNMicroGain(
                        previous.StartLeftGain,
                        previous.TargetLeftGain,
                        elapsed,
                        rampSamples));
                    startRightGain = Math.Max(1, EstimateNMicroGain(
                        previous.StartRightGain,
                        previous.TargetRightGain,
                        elapsed,
                        rampSamples));
                }

                var squaredVolume = checked((int)(
                    (long)logicalVolume * logicalVolume >> 15));
                var leftTarget = checked((int)(
                    (long)squaredVolume * EqualPower(initialEvent.RuntimePan) >> 15));
                var rightTarget = checked((int)(
                    (long)squaredVolume * EqualPower(127 - initialEvent.RuntimePan) >> 15));
                updates.Add(new N64SoundToolsEffectControlUpdate(
                    callbackOffset,
                    channelFrame,
                    mixerSampleOffset,
                    state.CurrentVolume,
                    logicalVolume,
                    squaredVolume,
                    startLeftGain,
                    startRightGain,
                    leftTarget,
                    rightTarget,
                    callbackOffset == 0 ? "initialVolumeAndPan" : "envelopeVolume"));
                previousLogicalVolume = logicalVolume;
            }

            if (state.Phase == EnvelopePhase.Sustain)
            {
                settledCallbackOffset = callbackOffset;
                break;
            }
        }

        if (activeCallbackCount == null && settledCallbackOffset == null)
        {
            throw new InvalidDataException(
                $"Sound Tools envelope did not settle within {MaximumEnvelopeCallbacks} callbacks");
        }

        long? stopSampleOffset = activeCallbackCount.HasValue
            ? EffectiveMixerSampleOffset(activeCallbackCount.Value, callbackStep)
            : null;
        long? repeatSampleCount = null;
        if (isInfiniteRepeat)
        {
            if (activeCallbackCount == 0)
            {
                throw new InvalidDataException(
                    "a same-callback BFX retrigger cannot be represented as an offline WAV cycle");
            }

            var repeatFadeOffset = stopSampleOffset!.Value;
            var fadeStartLeft = 1;
            var fadeStartRight = 1;
            if (updates.Count != 0)
            {
                var previous = updates[^1];
                var elapsed = repeatFadeOffset - previous.MixerSampleOffset;
                fadeStartLeft = Math.Max(1, EstimateNMicroGain(
                    previous.StartLeftGain,
                    previous.TargetLeftGain,
                    elapsed,
                    rampSamples));
                fadeStartRight = Math.Max(1, EstimateNMicroGain(
                    previous.StartRightGain,
                    previous.TargetRightGain,
                    elapsed,
                    rampSamples));
            }

            updates.Add(new N64SoundToolsEffectControlUpdate(
                activeCallbackCount!.Value,
                checked((activeCallbackCount.Value + 1) * ChannelTempoFixed),
                repeatFadeOffset,
                state.CurrentVolume,
                0,
                0,
                fadeStartLeft,
                fadeStartRight,
                0,
                0,
                "repeatRetriggerFade"));
            repeatSampleCount = EffectiveMixerSampleOffset(
                checked(activeCallbackCount.Value + 1), callbackStep);
            stopSampleOffset = null;
        }

        var lastUpdateEnd = updates.Count == 0
            ? 0L
            : checked(updates[^1].MixerSampleOffset + rampSamples);
        long? settledSampleOffset = settledCallbackOffset.HasValue
            ? Math.Max(
                EffectiveMixerSampleOffset(settledCallbackOffset.Value, callbackStep),
                lastUpdateEnd)
            : null;

        return new N64SoundToolsEffectControlTimeline(
            ResolutionBasis,
            VideoRefreshHz,
            ChannelTempoFixed,
            callbackStep,
            NaudioMicroframeSampleCount,
            rampSamples,
            initialEvent.RuntimePan,
            activeCallbackCount,
            stopSampleOffset,
            repeatSampleCount,
            settledSampleOffset,
            updates.ToArray());
    }

    /// <summary>
    ///     Sound Tools advances a 24.8-style channel clock once per NTSC
    ///     callback. The strict expiry comparison makes this the number of
    ///     audible callback intervals before a direct stop is interpreted.
    /// </summary>
    public static int CalculateFiniteActiveCallbackCount(int lengthRaw)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(lengthRaw);
        return checked((int)((long)lengthRaw * PlayerClockUnitsPerTick / ChannelTempoFixed));
    }

    /// <summary>
    ///     The shipped n_audio library rounds control processing to its
    ///     184-sample microframe after the scheduler's 16-sample timestamp gate.
    /// </summary>
    public static long EffectiveMixerSampleOffset(int callbackOffset, int callbackStepSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(callbackOffset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(callbackStepSamples);
        var timestamp = checked((long)callbackOffset * callbackStepSamples) & ~15L;
        return checked((timestamp + NaudioMicroframeSampleCount / 2) /
            NaudioMicroframeSampleCount * NaudioMicroframeSampleCount);
    }

    public static int EqualPower(int index)
    {
        if ((uint)index >= 128u)
            throw new ArgumentOutOfRangeException(nameof(index));

        return EqualPowerGains[index];
    }

    internal static uint CalculateLogicalVolume(
        byte volumeOperandRaw,
        int envelopeVolume,
        byte effectScale = DefaultEffectScale)
    {
        var volume = unchecked((uint)volumeOperandRaw * (uint)envelopeVolume *
            DefaultVelocity * effectScale) >> 13;
        if (volume > 32767)
            volume = 32767;
        return unchecked(volume * DefaultEffectMasterVolume) >> 15;
    }

    /// <summary>
    ///     Mirrors the active <c>N_MICRO</c> C-side gain estimate: a signed
    ///     Q16 additive rate is applied once per eight mixer samples. The
    ///     native code clamps an in-flight zero target to one, then installs
    ///     the exact (possibly zero) target at the segment boundary.
    /// </summary>
    internal static int EstimateNMicroGain(
        int start,
        int target,
        long elapsedMixerSamples,
        int segmentMixerSamples)
    {
        if (elapsedMixerSamples <= 0)
            return start;
        if (elapsedMixerSamples >= segmentMixerSamples)
            return target;

        var current = Math.Max(start, 1);
        var rateTarget = Math.Max(target, 1);
        var rate = (double)(rateTarget - current) * 8d / segmentMixerSamples;
        var rateMain = checked((int)Math.Floor(rate));
        var fraction = rate - rateMain;
        var rateLow = checked((ushort)(65535d * fraction));
        var steps = checked((int)elapsedMixerSamples >> 3);
        return checked(current + rateMain * steps +
            (int)((long)rateLow * steps >> 16));
    }

    private static int TimeToSamplesNoRound(int microseconds, uint mixerOutputRateHz)
    {
        var converted = (float)microseconds * mixerOutputRateHz / 1_000_000.0f + 0.5f;
        if (converted > int.MaxValue)
            throw new InvalidDataException("Sound Tools mixer time conversion exceeds signed range");
        return (int)converted;
    }

    private static int TimeToSamplesRoundedDownTo16(int microseconds, uint mixerOutputRateHz) =>
        TimeToSamplesNoRound(microseconds, mixerOutputRateHz) & ~15;

    private static int RoundToMicroframe(int sampleCount) => checked(
        (sampleCount + NaudioMicroframeSampleCount / 2) /
        NaudioMicroframeSampleCount * NaudioMicroframeSampleCount);

    private enum EnvelopePhase
    {
        Attack = 1,
        Decay = 2,
        Sustain = 3
    }

    private sealed class EnvelopeState
    {
        private readonly int _speedCalculation;
        private readonly float _attackCalculation;
        private readonly float _decayCalculation;

        private EnvelopeState(
            int currentVolume,
            int speedCalculation,
            float attackCalculation,
            float decayCalculation)
        {
            CurrentVolume = currentVolume;
            _speedCalculation = speedCalculation;
            _attackCalculation = attackCalculation;
            _decayCalculation = decayCalculation;
        }

        internal int CurrentVolume { get; private set; }

        internal EnvelopePhase Phase { get; private set; } = EnvelopePhase.Attack;

        internal static EnvelopeState Create(N64SoundToolsFxEnvelope envelope)
        {
            var speed = envelope.SpeedRaw == 0 ? 1 : envelope.SpeedRaw;
            // Retail Fdefa clamps only the overall speed. Zero attack/decay
            // durations branch to the next phase before either slope is used.
            return new EnvelopeState(
                envelope.InitialVolumeRaw,
                1024 / speed,
                envelope.AttackSpeedRaw == 0
                    ? 0.0f
                    : (float)((1.0 / (float)envelope.AttackSpeedRaw) *
                        (float)(envelope.PeakVolumeRaw - envelope.InitialVolumeRaw)),
                envelope.DecaySpeedRaw == 0
                    ? 0.0f
                    : (float)((1.0 / (float)envelope.DecaySpeedRaw) *
                        (float)(envelope.SustainVolumeRaw - envelope.PeakVolumeRaw)));
        }

        internal void Process(int channelFrame, N64SoundToolsFxEnvelope envelope)
        {
            switch (Phase)
            {
                case EnvelopePhase.Attack:
                {
                    var count = checked(((channelFrame >> 8) * _speedCalculation) >> 10);
                    if (count < envelope.AttackSpeedRaw)
                    {
                        CurrentVolume = envelope.InitialVolumeRaw +
                            (int)(_attackCalculation * (float)count);
                    }
                    else
                    {
                        Phase = EnvelopePhase.Decay;
                        CurrentVolume = envelope.PeakVolumeRaw;
                    }

                    break;
                }
                case EnvelopePhase.Decay:
                {
                    var count = checked((
                        ((channelFrame >> 8) - envelope.AttackSpeedRaw) *
                        _speedCalculation) >> 10);
                    if (count < envelope.DecaySpeedRaw)
                    {
                        CurrentVolume = envelope.PeakVolumeRaw +
                            (int)(_decayCalculation * (float)count);
                    }
                    else
                    {
                        Phase = EnvelopePhase.Sustain;
                        CurrentVolume = envelope.SustainVolumeRaw;
                    }

                    break;
                }
                case EnvelopePhase.Sustain:
                    break;
                default:
                    throw new InvalidDataException("unsupported Sound Tools envelope phase");
            }
        }
    }
}

/// <summary>
///     Bakes the proven BFX controls into a deterministic stored-rate stereo
///     representation. It intentionally does not claim RSP-bit-exact native
///     output: static pitch remains represented by WAV rate rather than by the
///     N64 resampler. Control events use the native cadence with the unknown
///     runtime mixer-microframe phase normalized to the effect start.
/// </summary>
public static class N64SoundToolsEffectPcmRenderer
{
    public const string RenderBasis =
        "storedRateStereoWithSourceDerivedControlTargetsAndNormalizedLinearTiming";
    public const string Fidelity =
        "notRspBitExactStaticPitchAsWavRateMixerPhaseNormalizedToEffectStart";
    public const string NoLoopBasis = "none";
    public const string StoredWaveLoopBasis = "relocatedStoredWave";
    public const string EffectCycleLoopBasis = "logicalEffectCycleApproximation";

    public static N64SoundToolsRenderedEffect Render(
        short[] decodedMono,
        N64SoundToolsEffectPlayback playback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decodedMono);
        ArgumentNullException.ThrowIfNull(playback);
        cancellationToken.ThrowIfCancellationRequested();

        var expectedDecodedFrames = checked((int)(
            playback.PointerWave.WaveLength / N64AdpcmDecoder.FrameSize *
            N64AdpcmDecoder.SamplesPerFrame));
        if (decodedMono.Length != expectedDecodedFrames)
        {
            throw new InvalidDataException(
                $"decoded PTR wave has {decodedMono.Length} samples; expected {expectedDecodedFrames}");
        }

        var timeline = playback.ControlTimeline;
        var storedLoop = playback.PointerWave.Loop;
        if (storedLoop is { CountRaw: not uint.MaxValue })
        {
            throw new InvalidDataException(
                $"PTR wave {playback.PointerWave.Index} has finite ALADPCM loop count " +
                $"0x{storedLoop.CountRaw:X8}; source-exact offline materialization is not proven");
        }

        ValidateStoredLoop(storedLoop, decodedMono.Length);
        var plan = CreatePlan(playback, decodedMono.Length);
        var interleavedLength = checked(plan.OutputSampleFrameCount * 2L);
        if (interleavedLength > Array.MaxLength)
            throw new InvalidDataException("rendered N64 effect exceeds the runtime PCM array limit");

        var interleaved = new short[(int)interleavedLength];
        var updates = timeline.ControlUpdates;
        var updateIndex = 0;
        for (var outputFrame = 0; outputFrame < plan.OutputSampleFrameCount; outputFrame++)
        {
            if ((outputFrame & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var nativeMixerTime = (double)outputFrame * playback.MixerOutputRateHz /
                playback.NearestWavRateHz;
            while (updateIndex + 1 < updates.Count &&
                   updates[updateIndex + 1].MixerSampleOffset <= nativeMixerTime)
            {
                updateIndex++;
            }

            var sourceIndex = ResolveSourceIndex(outputFrame, decodedMono.Length, storedLoop);
            var source = sourceIndex >= 0 ? decodedMono[sourceIndex] : (short)0;
            var update = updates[updateIndex];
            var leftGain = N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                update.StartLeftGain,
                update.TargetLeftGain,
                (long)Math.Floor(nativeMixerTime - update.MixerSampleOffset),
                timeline.MixerRampSampleCount);
            var rightGain = N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                update.StartRightGain,
                update.TargetRightGain,
                (long)Math.Floor(nativeMixerTime - update.MixerSampleOffset),
                timeline.MixerRampSampleCount);
            interleaved[outputFrame * 2] = ScalePcm16(source, leftGain);
            interleaved[outputFrame * 2 + 1] = ScalePcm16(source, rightGain);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new N64SoundToolsRenderedEffect(
            RenderBasis,
            Fidelity,
            playback.NearestWavRateHz,
            2,
            interleaved,
            plan,
            timeline);
    }

    internal static N64SoundToolsEffectRenderPlan CreatePlan(
        N64SoundToolsEffectPlayback playback,
        int decodedSampleFrameCount)
    {
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentOutOfRangeException.ThrowIfNegative(decodedSampleFrameCount);
        var timeline = playback.ControlTimeline;
        var storedLoop = playback.PointerWave.Loop;
        if (storedLoop is { CountRaw: not uint.MaxValue })
        {
            throw new InvalidDataException(
                $"PTR wave {playback.PointerWave.Index} has finite ALADPCM loop count " +
                $"0x{storedLoop.CountRaw:X8}; source-exact offline materialization is not proven");
        }
        ValidateStoredLoop(storedLoop, decodedSampleFrameCount);

        long outputFrames;
        N64SoundToolsRenderedLoop? outputLoop = null;
        string termination;
        if (playback.Continuation.Classification ==
            N64SoundToolsFxContinuationResolver.InfiniteRepeatClassification)
        {
            if (timeline.RepeatMixerSampleCount is not { } repeatSamples)
                throw new InvalidDataException("classified BFX repeat has no resolved cycle length");
            outputFrames = MixerSamplesToOutputFramesCeiling(repeatSamples, playback);
            if (outputFrames <= 0)
                throw new InvalidDataException("classified BFX repeat resolves an empty output cycle");
            outputLoop = new N64SoundToolsRenderedLoop(
                0,
                checked((int)outputFrames),
                EffectCycleLoopBasis);
            termination = "infiniteEffectRepeat";
        }
        else if (playback.InitialEvent.LengthMode ==
                 N64SoundToolsFxInitialEventResolver.FiniteLengthMode)
        {
            if (timeline.StopMixerSampleOffset is not { } stopSamples)
                throw new InvalidDataException("finite BFX event has no resolved stop boundary");
            var stopFrames = MixerSamplesToOutputFramesCeiling(stopSamples, playback);
            outputFrames = storedLoop == null
                ? Math.Min(decodedSampleFrameCount, stopFrames)
                : stopFrames;
            termination = outputFrames < stopFrames ? "naturalWaveEnd" : "finiteEffectStop";
        }
        else if (storedLoop == null)
        {
            outputFrames = decodedSampleFrameCount;
            termination = "naturalWaveEnd";
        }
        else
        {
            if (timeline.SettledMixerSampleOffset is not { } settledSamples)
                throw new InvalidDataException("indefinite looped BFX event has no settled control boundary");
            var stableOutputFrame = MixerSamplesToOutputFramesCeiling(settledSamples, playback);
            var sourceLoopStart = checked((int)storedLoop.Start);
            var sourceLoopEnd = checked((int)storedLoop.End);
            var loopLength = checked(sourceLoopEnd - sourceLoopStart);
            long relocatedStart;
            if (stableOutputFrame <= sourceLoopStart)
            {
                relocatedStart = sourceLoopStart;
            }
            else if (stableOutputFrame <= sourceLoopEnd)
            {
                relocatedStart = sourceLoopEnd;
            }
            else
            {
                relocatedStart = checked(sourceLoopEnd +
                    DivideCeiling(stableOutputFrame - sourceLoopEnd, loopLength) * loopLength);
            }

            var relocatedEnd = checked(relocatedStart + loopLength);
            outputFrames = relocatedEnd;
            outputLoop = new N64SoundToolsRenderedLoop(
                checked((int)relocatedStart),
                checked((int)relocatedEnd),
                StoredWaveLoopBasis);
            termination = "infiniteStoredWaveLoop";
        }

        if (outputFrames > int.MaxValue)
            throw new InvalidDataException("rendered N64 effect sample-frame count exceeds signed range");

        return new N64SoundToolsEffectRenderPlan(
            checked((int)outputFrames),
            termination,
            outputLoop);
    }

    internal static short ScalePcm16(short sample, double gain)
    {
        var scaled = (double)sample * gain / 32768d;
        var rounded = scaled >= 0
            ? Math.Floor(scaled + 0.5d)
            : Math.Ceiling(scaled - 0.5d);
        return (short)Math.Clamp(rounded, short.MinValue, short.MaxValue);
    }

    private static int ResolveSourceIndex(
        int outputFrame,
        int decodedSampleFrameCount,
        N64SoundToolsAdpcmLoop? storedLoop)
    {
        if (storedLoop == null)
            return outputFrame < decodedSampleFrameCount ? outputFrame : -1;

        var loopEnd = checked((int)storedLoop.End);
        if (outputFrame < loopEnd)
            return outputFrame;
        var loopStart = checked((int)storedLoop.Start);
        var loopLength = checked(loopEnd - loopStart);
        return checked(loopStart + (outputFrame - loopEnd) % loopLength);
    }

    private static long MixerSamplesToOutputFramesCeiling(
        long mixerSamples,
        N64SoundToolsEffectPlayback playback)
    {
        return DivideCeiling(
            checked(mixerSamples * playback.NearestWavRateHz),
            playback.MixerOutputRateHz);
    }

    private static long DivideCeiling(long numerator, long denominator)
    {
        if (numerator < 0 || denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(numerator));
        return numerator == 0 ? 0 : checked((numerator - 1) / denominator + 1);
    }

    private static void ValidateStoredLoop(
        N64SoundToolsAdpcmLoop? storedLoop,
        int decodedSampleFrameCount)
    {
        if (storedLoop == null)
            return;
        if (storedLoop.Start >= storedLoop.End || storedLoop.End > decodedSampleFrameCount)
        {
            throw new InvalidDataException(
                $"stored ALADPCM loop [{storedLoop.Start},{storedLoop.End}) is outside " +
                $"the {decodedSampleFrameCount}-sample decoded wave");
        }
    }
}

public sealed record N64SoundToolsEffectControlTimeline(
    string Basis,
    int VideoRefreshHz,
    int ChannelTempoFixed,
    int MixerCallbackStepSamples,
    int MixerMicroframeSampleCount,
    int MixerRampSampleCount,
    byte RuntimePan,
    int? ActiveCallbackCount,
    long? StopMixerSampleOffset,
    long? RepeatMixerSampleCount,
    long? SettledMixerSampleOffset,
    IReadOnlyList<N64SoundToolsEffectControlUpdate> ControlUpdates);

public sealed record N64SoundToolsEffectControlUpdate(
    int CallbackOffset,
    int ChannelFrameFixed,
    long MixerSampleOffset,
    int EnvelopeVolume,
    uint LogicalVolume,
    int SquaredVolume,
    int StartLeftGain,
    int StartRightGain,
    int TargetLeftGain,
    int TargetRightGain,
    string Kind);

public sealed record N64SoundToolsRenderedLoop(
    int StartSampleFrame,
    int EndSampleFrameExclusive,
    string Basis);

public sealed record N64SoundToolsEffectRenderPlan(
    int OutputSampleFrameCount,
    string Termination,
    N64SoundToolsRenderedLoop? Loop);

public sealed record N64SoundToolsRenderedEffect(
    string Basis,
    string Fidelity,
    int SampleRateHz,
    int ChannelCount,
    short[] InterleavedPcm16,
    N64SoundToolsEffectRenderPlan Plan,
    N64SoundToolsEffectControlTimeline ControlTimeline);
