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
        var plan = Prepare(decodedMono, playback, cancellationToken);
        return RenderPrepared(decodedMono, playback, plan, cancellationToken);
    }

    /// <summary>Preserves complete array-render admission before either output representation is allocated.</summary>
    internal static N64SoundToolsEffectRenderPlan Prepare(short[] decodedMono,
        N64SoundToolsEffectPlayback playback, CancellationToken cancellationToken)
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

        return plan;
    }

    /// <summary>Materializes the original public result after the unchanged complete render admission.</summary>
    internal static N64SoundToolsRenderedEffect RenderPrepared(short[] decodedMono,
        N64SoundToolsEffectPlayback playback, N64SoundToolsEffectRenderPlan plan,
        CancellationToken cancellationToken)
    {
        var interleaved = new short[checked(plan.OutputSampleFrameCount * 2)];
        var updateIndex = 0;
        RenderFrames(decodedMono, playback, 0, interleaved, ref updateIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new N64SoundToolsRenderedEffect(
            RenderBasis,
            Fidelity,
            playback.NearestWavRateHz,
            2,
            interleaved,
            plan,
            playback.ControlTimeline);
    }

    /// <summary>Produces already admitted stereo frames in one reusable buffer of at most 4096 frames.</summary>
    /// <remarks>The original decoded mono wave and control timeline remain retained; consume each block before advancing.</remarks>
    internal static IEnumerable<ReadOnlyMemory<short>> RenderPreparedBlocks(short[] decodedMono,
        N64SoundToolsEffectPlayback playback, N64SoundToolsEffectRenderPlan plan,
        CancellationToken cancellationToken)
    {
        var buffer = new short[Math.Min(plan.OutputSampleFrameCount, 4096) * 2];
        var updateIndex = 0;
        for (var firstFrame = 0; firstFrame < plan.OutputSampleFrameCount;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frames = Math.Min(4096, plan.OutputSampleFrameCount - firstFrame);
            RenderFrames(decodedMono, playback, firstFrame, buffer.AsSpan(0, frames * 2),
                ref updateIndex, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            yield return buffer.AsMemory(0, frames * 2);
            firstFrame += frames;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Applies the original sample math using global frame time and a monotonically advancing control cursor.</summary>
    private static void RenderFrames(short[] decodedMono, N64SoundToolsEffectPlayback playback,
        int firstFrame, Span<short> interleaved, ref int updateIndex, CancellationToken cancellationToken)
    {
        var timeline = playback.ControlTimeline;
        var storedLoop = playback.PointerWave.Loop;
        var updates = timeline.ControlUpdates;
        for (var frame = 0; frame < interleaved.Length / 2; frame++)
        {
            var outputFrame = firstFrame + frame;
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
            interleaved[frame * 2] = ScalePcm16(source, leftGain);
            interleaved[frame * 2 + 1] = ScalePcm16(source, rightGain);
        }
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
