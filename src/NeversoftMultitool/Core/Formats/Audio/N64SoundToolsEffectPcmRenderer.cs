namespace NeversoftMultitool.Core.Formats.Audio;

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
        {
            throw new InvalidDataException("rendered N64 effect exceeds the runtime PCM array limit");
        }

        var interleaved = new short[(int)interleavedLength];
        var updates = timeline.ControlUpdates;
        var updateIndex = 0;
        for (var outputFrame = 0; outputFrame < plan.OutputSampleFrameCount; outputFrame++)
        {
            if ((outputFrame & 0xFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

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
            {
                throw new InvalidDataException("classified BFX repeat has no resolved cycle length");
            }

            outputFrames = MixerSamplesToOutputFramesCeiling(repeatSamples, playback);
            if (outputFrames <= 0)
            {
                throw new InvalidDataException("classified BFX repeat resolves an empty output cycle");
            }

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
            {
                throw new InvalidDataException("finite BFX event has no resolved stop boundary");
            }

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
            {
                throw new InvalidDataException("indefinite looped BFX event has no settled control boundary");
            }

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
        {
            throw new InvalidDataException("rendered N64 effect sample-frame count exceeds signed range");
        }

        return new N64SoundToolsEffectRenderPlan(
            checked((int)outputFrames),
            termination,
            outputLoop);
    }

    internal static short ScalePcm16(short sample, double gain)
    {
        var scaled = sample * gain / 32768d;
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
        {
            return outputFrame < decodedSampleFrameCount ? outputFrame : -1;
        }

        var loopEnd = checked((int)storedLoop.End);
        if (outputFrame < loopEnd)
        {
            return outputFrame;
        }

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
        {
            throw new ArgumentOutOfRangeException(nameof(numerator));
        }

        return numerator == 0 ? 0 : checked((numerator - 1) / denominator + 1);
    }

    private static void ValidateStoredLoop(
        N64SoundToolsAdpcmLoop? storedLoop,
        int decodedSampleFrameCount)
    {
        if (storedLoop == null)
        {
            return;
        }

        if (storedLoop.Start >= storedLoop.End || storedLoop.End > decodedSampleFrameCount)
        {
            throw new InvalidDataException(
                $"stored ALADPCM loop [{storedLoop.Start},{storedLoop.End}) is outside " +
                $"the {decodedSampleFrameCount}-sample decoded wave");
        }
    }
}
