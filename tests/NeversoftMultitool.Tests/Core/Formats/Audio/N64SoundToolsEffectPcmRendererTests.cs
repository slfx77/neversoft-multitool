using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64SoundToolsEffectPcmRendererTests
{
    [Fact]
    public void Timeline_NtscClockHardStopAndNMicroTargets_AreSourceExact()
    {
        var timeline = N64SoundToolsEffectControlTimelineResolver.Resolve(
            BuildInitialEvent(
                new N64SoundToolsFxEnvelope(1, 127, 1, 127, 32, 64, 16),
                panOperand: 0x7F,
                volume: 0x7F,
                length: 112),
            new N64SoundToolsFxContinuation(
                N64SoundToolsFxContinuationResolver.StopAfterFiniteEventClassification,
                1,
                null,
                null),
            22_047);

        Assert.Equal(N64SoundToolsEffectControlTimelineResolver.ResolutionBasis, timeline.Basis);
        Assert.Equal(60, timeline.VideoRefreshHz);
        Assert.Equal(409, timeline.ChannelTempoFixed);
        Assert.Equal(367, timeline.MixerCallbackStepSamples);
        Assert.Equal(184, timeline.MixerMicroframeSampleCount);
        Assert.Equal(368, timeline.MixerRampSampleCount);
        Assert.Equal(70, timeline.ActiveCallbackCount);
        Assert.Equal(25_760, timeline.StopMixerSampleOffset);
        Assert.Null(timeline.RepeatMixerSampleCount);

        var first = timeline.ControlUpdates[0];
        Assert.Equal(0, first.CallbackOffset);
        Assert.Equal(409, first.ChannelFrameFixed);
        Assert.Equal(127, first.EnvelopeVolume);
        Assert.Equal(32_004u, first.LogicalVolume);
        Assert.Equal(31_257, first.SquaredVolume);
        Assert.Equal(1, first.StartLeftGain);
        Assert.Equal(1, first.StartRightGain);
        Assert.Equal(22_237, first.TargetLeftGain);
        Assert.Equal(21_964, first.TargetRightGain);
        Assert.Equal("initialVolumeAndPan", first.Kind);

        Assert.True(timeline.ControlUpdates.Count > 1);
        Assert.DoesNotContain(timeline.ControlUpdates,
            static update => update.Kind.Contains("release", StringComparison.Ordinal));
    }

    [Fact]
    public void EqualPower_EndpointsCentreAndWholeTableHash_AreExact()
    {
        Assert.Equal(32_767, N64SoundToolsEffectControlTimelineResolver.EqualPower(0));
        Assert.Equal(23_313, N64SoundToolsEffectControlTimelineResolver.EqualPower(63));
        Assert.Equal(23_026, N64SoundToolsEffectControlTimelineResolver.EqualPower(64));
        Assert.Equal(0, N64SoundToolsEffectControlTimelineResolver.EqualPower(127));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            N64SoundToolsEffectControlTimelineResolver.EqualPower(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            N64SoundToolsEffectControlTimelineResolver.EqualPower(128));

        var serialized = new byte[128 * sizeof(short)];
        for (var i = 0; i < 128; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(
                serialized.AsSpan(i * sizeof(short)),
                checked((short)N64SoundToolsEffectControlTimelineResolver.EqualPower(i)));
        }

        Assert.Equal(
            "5342DC7EBDCAB496BA88B4002BB6D50CFD9F2AD68A6323AEA5AAD3B8A504EC5C",
            Convert.ToHexString(SHA256.HashData(serialized)));
    }

    [Fact]
    public void Timeline_DefaultVolumeSquaringAndPanEndpoints_AreExact()
    {
        static N64SoundToolsEffectControlUpdate ResolveFirst(byte pan, byte volume)
        {
            var timeline = N64SoundToolsEffectControlTimelineResolver.Resolve(
                BuildInitialEvent(
                    new N64SoundToolsFxEnvelope(1, 127, 1, 127, 1, 127, 1),
                    pan,
                    volume,
                    48),
                new N64SoundToolsFxContinuation(
                    N64SoundToolsFxContinuationResolver.StopAfterFiniteEventClassification,
                    1,
                    null,
                    null),
                22_047);
            return timeline.ControlUpdates[0];
        }

        var silent = ResolveFirst(0x7F, 0);
        Assert.Equal(0u, silent.LogicalVolume);
        Assert.Equal(0, silent.SquaredVolume);
        Assert.Equal(0, silent.TargetLeftGain);
        Assert.Equal(0, silent.TargetRightGain);

        var midpointVolume = ResolveFirst(0x7F, 64);
        Assert.Equal(16_128u, midpointVolume.LogicalVolume);
        Assert.Equal(7_938, midpointVolume.SquaredVolume);
        Assert.Equal(5_647, midpointVolume.TargetLeftGain);
        Assert.Equal(5_578, midpointVolume.TargetRightGain);

        var hardLeft = ResolveFirst(0, 127);
        Assert.Equal(0, hardLeft.CallbackOffset);
        Assert.Equal(31_257, hardLeft.SquaredVolume);
        Assert.Equal(31_256, hardLeft.TargetLeftGain);
        Assert.Equal(0, hardLeft.TargetRightGain);

        var hardRight = ResolveFirst(0xFE, 127);
        Assert.Equal(0, hardRight.TargetLeftGain);
        Assert.Equal(31_256, hardRight.TargetRightGain);
    }

    [Fact]
    public void Timeline_ZeroEffectScaleAnnihilatesEveryEnvelopeBeforeTheNMicroRamp()
    {
        var timeline = N64SoundToolsEffectControlTimelineResolver.Resolve(
            BuildInitialEvent(
                new N64SoundToolsFxEnvelope(1, 127, 4, 96, 5, 48, 16),
                panOperand: 0x7F,
                volume: 0x7F,
                length: 48),
            new N64SoundToolsFxContinuation(
                N64SoundToolsFxContinuationResolver.StopAfterFiniteEventClassification,
                1,
                null,
                null),
            22_047,
            effectScale: 0);

        var update = Assert.Single(timeline.ControlUpdates);
        Assert.Equal(0u, update.LogicalVolume);
        Assert.Equal(0, update.SquaredVolume);
        Assert.Equal(1, update.StartLeftGain);
        Assert.Equal(1, update.StartRightGain);
        Assert.Equal(0, update.TargetLeftGain);
        Assert.Equal(0, update.TargetRightGain);
        Assert.Equal(1,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                update.StartLeftGain,
                update.TargetLeftGain,
                timeline.MixerRampSampleCount - 1,
                timeline.MixerRampSampleCount));
        Assert.Equal(0,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                update.StartLeftGain,
                update.TargetLeftGain,
                timeline.MixerRampSampleCount,
                timeline.MixerRampSampleCount));
    }

    [Fact]
    public void NMicroGain_UsesEightSampleAdditiveRateAndExactBoundaryTarget()
    {
        Assert.Equal(1,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 22_237, 7, 368));
        Assert.Equal(484,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 22_237, 8, 368));
        Assert.Equal(21_753,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 22_237, 367, 368));
        Assert.Equal(22_237,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 22_237, 368, 368));

        Assert.Equal(1,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 0, 367, 368));
        Assert.Equal(0,
            N64SoundToolsEffectControlTimelineResolver.EstimateNMicroGain(
                1, 0, 368, 368));
    }

    [Fact]
    public void Timeline_ZeroSpeedAttackDecayAndUnusedReleaseFollowRetailRules()
    {
        var timeline = N64SoundToolsEffectControlTimelineResolver.Resolve(
            BuildInitialEvent(
                new N64SoundToolsFxEnvelope(0, 10, 0, 100, 0, 50, 0),
                0x7F,
                0x7F,
                48),
            new N64SoundToolsFxContinuation(
                N64SoundToolsFxContinuationResolver.StopAfterFiniteEventClassification,
                1,
                null,
                null),
            22_047);

        Assert.Equal([100, 50],
            timeline.ControlUpdates.Select(static update => update.EnvelopeVolume));
        Assert.Equal([0, 1],
            timeline.ControlUpdates.Select(static update => update.CallbackOffset));
        Assert.Equal(736, timeline.SettledMixerSampleOffset);
    }

    [Fact]
    public void Renderer_FiniteStoredLoopMaterializesThroughHardStopWithoutOutputLoop()
    {
        var fixture = ResolveFixture(
            localWave: 1,
            length: 48,
            indefinite: false,
            infiniteRepeat: false);
        var decoded = DecodeFixtureWave(fixture.WaveData, fixture.Playback.PointerWave);

        var rendered = N64SoundToolsEffectPcmRenderer.Render(
            decoded, fixture.Playback, TestContext.Current.CancellationToken);

        Assert.Equal(2, rendered.ChannelCount);
        Assert.Equal(fixture.Playback.NearestWavRateHz, rendered.SampleRateHz);
        Assert.Equal("finiteEffectStop", rendered.Plan.Termination);
        Assert.Null(rendered.Plan.Loop);
        Assert.True(rendered.Plan.OutputSampleFrameCount > decoded.Length);
        Assert.Equal(rendered.Plan.OutputSampleFrameCount * 2, rendered.InterleavedPcm16.Length);

        const int stableFrame = 1_000;
        Assert.Equal(rendered.InterleavedPcm16[stableFrame * 2],
            rendered.InterleavedPcm16[(stableFrame + 16) * 2]);
        Assert.Equal(rendered.InterleavedPcm16[stableFrame * 2 + 1],
            rendered.InterleavedPcm16[(stableFrame + 16) * 2 + 1]);
    }

    [Fact]
    public void Renderer_UnloopedWaveEndingBeforeFiniteStopKeepsNaturalLength()
    {
        var fixture = ResolveFixture(
            localWave: 0,
            length: 48,
            indefinite: false,
            infiniteRepeat: false);
        var decoded = DecodeFixtureWave(fixture.WaveData, fixture.Playback.PointerWave);

        var rendered = N64SoundToolsEffectPcmRenderer.Render(
            decoded, fixture.Playback, TestContext.Current.CancellationToken);

        Assert.Equal(decoded.Length, rendered.Plan.OutputSampleFrameCount);
        Assert.Equal("naturalWaveEnd", rendered.Plan.Termination);
        Assert.Null(rendered.Plan.Loop);
        Assert.Equal(decoded.Length * 2, rendered.InterleavedPcm16.Length);
    }

    [Fact]
    public void Renderer_IndefiniteStoredLoopRelocatesPastStartupRamp()
    {
        var fixture = ResolveFixture(
            localWave: 1,
            length: 0x7FFF,
            indefinite: true,
            infiniteRepeat: false);
        var decoded = DecodeFixtureWave(fixture.WaveData, fixture.Playback.PointerWave);

        var rendered = N64SoundToolsEffectPcmRenderer.Render(
            decoded, fixture.Playback, TestContext.Current.CancellationToken);
        var loop = Assert.IsType<N64SoundToolsRenderedLoop>(rendered.Plan.Loop);

        Assert.Equal(N64SoundToolsEffectPcmRenderer.StoredWaveLoopBasis, loop.Basis);
        Assert.True(loop.StartSampleFrame > fixture.Playback.PointerWave.Loop!.Start);
        Assert.Equal(16, loop.EndSampleFrameExclusive - loop.StartSampleFrame);
        Assert.Equal(loop.EndSampleFrameExclusive, rendered.Plan.OutputSampleFrameCount);
        Assert.Equal(rendered.InterleavedPcm16[loop.StartSampleFrame * 2],
            rendered.InterleavedPcm16[(loop.EndSampleFrameExclusive - 16) * 2]);
    }

    [Fact]
    public void Renderer_InfiniteBfxRepeatEmitsExplicitLogicalCycleApproximation()
    {
        var fixture = ResolveFixture(
            localWave: 1,
            length: 178,
            indefinite: false,
            infiniteRepeat: true);
        var decoded = DecodeFixtureWave(fixture.WaveData, fixture.Playback.PointerWave);

        var rendered = N64SoundToolsEffectPcmRenderer.Render(
            decoded, fixture.Playback, TestContext.Current.CancellationToken);
        var loop = Assert.IsType<N64SoundToolsRenderedLoop>(rendered.Plan.Loop);

        Assert.Equal(N64SoundToolsEffectPcmRenderer.EffectCycleLoopBasis, loop.Basis);
        Assert.Equal(0, loop.StartSampleFrame);
        Assert.Equal(rendered.Plan.OutputSampleFrameCount, loop.EndSampleFrameExclusive);
        Assert.Equal("infiniteEffectRepeat", rendered.Plan.Termination);

        // Sound Tools carries its 24.8 deadline remainder through Fnext. The
        // first restart takes 112 callbacks but the next takes 111, proving
        // that this compact one-cycle WAV loop is an advertised approximation.
        var firstRestartCallback =
            N64SoundToolsEffectControlTimelineResolver.CalculateFiniteActiveCallbackCount(178) + 1;
        var secondRestartCallback =
            N64SoundToolsEffectControlTimelineResolver.CalculateFiniteActiveCallbackCount(178 * 2) + 1;
        Assert.Equal(112, firstRestartCallback);
        Assert.Equal(223, secondRestartCallback);
        Assert.Equal(111, secondRestartCallback - firstRestartCallback);
        static int RestartCallback(int ordinal) => checked((int)(
            (long)ordinal * 178 * 256 /
            N64SoundToolsEffectControlTimelineResolver.ChannelTempoFixed + 1));
        Assert.Equal([112, 223, 335, 446, 558, 669, 780, 892],
            Enumerable.Range(1, 8).Select(RestartCallback));
        var fullPhaseGaps = Enumerable.Range(1, 409)
            .Select(ordinal => RestartCallback(ordinal + 1) - RestartCallback(ordinal))
            .ToArray();
        Assert.Equal(240, fullPhaseGaps.Count(static gap => gap == 111));
        Assert.Equal(169, fullPhaseGaps.Count(static gap => gap == 112));

        var fade = rendered.ControlTimeline.ControlUpdates[^1];
        Assert.Equal("repeatRetriggerFade", fade.Kind);
        Assert.Equal(40_664, fade.MixerSampleOffset);
        Assert.Equal(41_032, rendered.ControlTimeline.RepeatMixerSampleCount);
        Assert.Equal(22_237, fade.StartLeftGain);
        Assert.Equal(21_964, fade.StartRightGain);
        Assert.Equal(0, fade.TargetLeftGain);
        Assert.Equal(0, fade.TargetRightGain);
        Assert.True(fade.MixerSampleOffset < rendered.ControlTimeline.RepeatMixerSampleCount);
        Assert.Contains(rendered.InterleavedPcm16, sample => sample != 0);
    }

    [Fact]
    public void Renderer_PreCancelledRejectsBeforeAllocation()
    {
        var fixture = ResolveFixture(0, 48, indefinite: false, infiniteRepeat: false);
        var decoded = DecodeFixtureWave(fixture.WaveData, fixture.Playback.PointerWave);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            N64SoundToolsEffectPcmRenderer.Render(
                decoded, fixture.Playback, cancellation.Token));
    }

    private static N64SoundToolsFxInitialEvent BuildInitialEvent(
        N64SoundToolsFxEnvelope envelope,
        byte panOperand,
        byte volume,
        int length) => new(
        0,
        N64SoundToolsFxInitialEventResolver.InterpreterProvenInitialEventBasis,
        0,
        0,
        null,
        envelope,
        panOperand,
        (byte)(panOperand >> 1),
        volume,
        0x30,
        N64SoundToolsFxInitialEventResolver.NoteKind,
        length,
        length < 0x80 ? 1 : 2,
        length == 0x7FFF
            ? N64SoundToolsFxInitialEventResolver.IndefiniteLengthMode
            : N64SoundToolsFxInitialEventResolver.FiniteLengthMode);

    private static Fixture ResolveFixture(
        byte localWave,
        int length,
        bool indefinite,
        bool infiniteRepeat)
    {
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(0, 0);
        var pointer = N64SoundToolsBank.ParsePointer(pointerData);
        var payload = BuildEvent(localWave, length, indefinite, infiniteRepeat);
        var payloads = infiniteRepeat || (payload.Length & 1) != 0
            ? new[] { payload, payload }
            : new[] { payload };
        var fx = N64SoundToolsFxBank.Parse(
            N64SoundToolsFxBankTests.BuildFxData(payloads, [0, 1, 2]),
            pointer);
        var playback = N64SoundToolsEffectPlaybackResolver.Resolve(
            fx, pointer, 0, 22_047);
        return new Fixture(playback, waveData);
    }

    private static byte[] BuildEvent(
        byte localWave,
        int length,
        bool indefinite,
        bool infiniteRepeat)
    {
        var bytes = new List<byte>();
        if (infiniteRepeat)
        {
            bytes.Add(0x95);
            bytes.Add(0xFF);
        }

        bytes.AddRange([
            0x81, localWave,
            0x84, 1, 0x7F, 1, 0x7F, 1, 0x7F, 0x10,
            0x9C, 0x7F,
            0xA6, 0x7F,
            0x30
        ]);
        var encodedLength = indefinite ? 0x7FFF : length;
        if (encodedLength < 0x80)
        {
            bytes.Add((byte)encodedLength);
        }
        else
        {
            bytes.Add((byte)(0x80 | encodedLength >> 8));
            bytes.Add((byte)encodedLength);
        }

        bytes.Add(infiniteRepeat ? (byte)0x96 : (byte)0x80);
        if (infiniteRepeat)
            bytes.Add(0x80);
        return bytes.ToArray();
    }

    private static short[] DecodeFixtureWave(
        byte[] waveData,
        N64SoundToolsWaveDescriptor wave) => N64AdpcmDecoder.Decode(
        waveData.AsSpan((int)wave.WaveBase, (int)wave.WaveLength),
        wave.Book);

    private sealed record Fixture(
        N64SoundToolsEffectPlayback Playback,
        byte[] WaveData);
}
