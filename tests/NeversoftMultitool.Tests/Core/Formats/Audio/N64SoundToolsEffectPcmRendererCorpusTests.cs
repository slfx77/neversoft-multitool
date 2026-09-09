using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64SoundToolsEffectPcmRendererCorpusTests(TestPaths paths)
{
    private const string CommonGetVolSha256 =
        "C3B782EBDC73CC095736ECA15641A17A79F0990CC726D60BE0B7AF9DBC1D595E";

    private const string CommonEqualPowerSha256 =
        "5342DC7EBDCAB496BA88B4002BB6D50CFD9F2AD68A6323AEA5AAD3B8A504EC5C";

    private static readonly BuildExpected[] Builds =
    [
        new("thps1", "Tony Hawk's Pro Skater (2000-2-29, N64 - Final)",
            "Tony Hawk's Pro Skater (USA).z64", 178,
            123, 0,
            "finiteEffectStop:119,infiniteStoredWaveLoop:53,naturalWaveEnd:6",
            "none:125,relocatedStoredWave:53",
            "A896024C7AFEEFA16413C637DAD07666FA9E6D33C5B42EB87D07670C1A42B1C7",
            0xA2558,
            "30CC85E1C0B40F86A85EA737B7F2810AE3423989B8A85DB61ECBDB87B3CE846A",
            0xA2678, 0xDCB20),
        new("thps2", "Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64", 322,
            257, 0,
            "finiteEffectStop:5,infiniteStoredWaveLoop:65,naturalWaveEnd:252",
            "none:257,relocatedStoredWave:65",
            "3E13300AC67B09EA5E7BD844CF8CFE12EC8352FBDC8395B770949343C4F4E653",
            0xC0638,
            "0A6172204F2C42D309ADD890E3D41A58721F02D0811A169ABDFEBEAFFE21B547",
            0xC0758, 0xE7AC0),
        new("thps3", "Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)",
            "Tony Hawk's Pro Skater 3 (USA).z64", 186,
            138, 0,
            "finiteEffectStop:132,infiniteStoredWaveLoop:47,naturalWaveEnd:7",
            "none:139,relocatedStoredWave:47",
            "4CC385B8F25A473245DB300096E9516A5F0EB6FC3FCA7104E716EE2AA31A98FA",
            0xC5348,
            "8F47400F61C73F887F9CCE37AEE1B9F508F7C9E7A99F56C1DBD6FF542C8E32DC",
            0xC5468, 0xEB8E0),
        new("spiderman", "Spider-Man (2000-11-21, N64 - Final)",
            "Spider-Man (USA).z64", 994,
            822, 1,
            "finiteEffectStop:497,infiniteEffectRepeat:1,infiniteStoredWaveLoop:166,naturalWaveEnd:330",
            "logicalEffectCycleApproximation:1,none:827,relocatedStoredWave:166",
            "95C06B9791491E40089419272FE0C43D76738A4E68CBC6DFE10DFE22D033EAB9",
            0xC8D08,
            "529ACF9E7EBB62B7B7975FDFCC764DE6EB969BA94B0E7561D59D9C0BB18138D4",
            0xC8E28, 0xF2BA0)
    ];

    private static readonly RepresentativeExpected[] RepresentativeEffects =
    [
        new("thps1", 134, 88, 12_912, null, null,
            112, "stopAfterFiniteEvent", 70, 25_760, null, 7_728, 21,
            11_024, 12_881, "finiteEffectStop",
            null, null, null,
            "6BD7C0604383A5A63217467EAD1321F0FB6134ADF2F1376516911563C5A7B497"),
        new("thps2", 35, 35, 14_752, 16, 14_752,
            128, "stopAfterFiniteEvent", 80, 29_440, null, 368, 1,
            22_047, 29_440, "finiteEffectStop",
            null, null, null,
            "1F2ACC6D01FEE6528D9EE95A28FA5ACF3E1E6D484950FB97A94C74813D2A6E8B"),
        new("thps3", 11, 82, 7_296, 16, 7_279,
            32, "stopAfterFiniteEvent", 20, 7_360, null, 368, 1,
            22_047, 7_360, "finiteEffectStop",
            null, null, null,
            "1C0D8DA3840E6A547D200B4E461C39B4D8216784AEF8AD157397C744606C7448"),
        new("spiderman", 59, 59, 25_744, 16, 25_732,
            178, "infiniteRepeat", 111, null, 41_032, 41_032, 2,
            11_679, 21_736, "infiniteEffectRepeat",
            0, 21_736, N64SoundToolsEffectPcmRenderer.EffectCycleLoopBasis,
            "872E23B08411FE2472C7B531C22078DC908722EC579CDF45873727E71AD408EF")
    ];

    [CorpusFact]
    public void FinalRomCorpus_All1680EffectsHaveExactControlTimelinesAndRenderPlans()
    {
        var totalEffects = 0;
        var totalFiniteEffects = 0;
        var totalFiniteEffectsUsingStoredLoops = 0;
        var totalStoredLoopPlans = 0;
        var totalRepeatPlans = 0;
        var nonFlatEnvelopeEffects = new List<(string BuildKey, int EffectIndex)>();
        var audiblyAnimatedEnvelopeEffects = new List<(string BuildKey, int EffectIndex)>();

        foreach (var expected in Builds)
        {
            var corpus = LoadCorpus(expected);
            var canonical = new StringBuilder();
            var terminationCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var loopBasisCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var finiteCount = 0;
            var repeatCount = 0;

            for (var effectIndex = 0; effectIndex < corpus.FxBank.EffectCount; effectIndex++)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var playback = N64SoundToolsEffectPlaybackResolver.Resolve(
                    corpus.FxBank,
                    corpus.PointerBank,
                    effectIndex,
                    corpus.MixerRateHz);
                var wave = playback.PointerWave;
                var encoded = corpus.WaveData.AsSpan(
                    (int)wave.WaveBase,
                    (int)wave.WaveLength);
                var decodedFrames = N64AdpcmDecoder.Decode(encoded, wave.Book).Length;
                var plan = N64SoundToolsEffectPcmRenderer.CreatePlan(playback, decodedFrames);
                var timeline = playback.ControlTimeline;

                Assert.Equal(N64SoundToolsEffectControlTimelineResolver.ResolutionBasis,
                    timeline.Basis);
                Assert.Equal(60, timeline.VideoRefreshHz);
                Assert.Equal(409, timeline.ChannelTempoFixed);
                Assert.Equal(367, timeline.MixerCallbackStepSamples);
                Assert.Equal(184, timeline.MixerMicroframeSampleCount);
                Assert.Equal(368, timeline.MixerRampSampleCount);
                Assert.InRange(timeline.RuntimePan, (byte)0, (byte)127);
                Assert.NotEmpty(timeline.ControlUpdates);
                Assert.True(plan.OutputSampleFrameCount > 0);
                Assert.All(timeline.ControlUpdates, static update =>
                {
                    Assert.True(update.CallbackOffset >= 0);
                    Assert.True(update.ChannelFrameFixed > 0);
                    Assert.True(update.MixerSampleOffset >= 0);
                    Assert.InRange(update.EnvelopeVolume, 0, byte.MaxValue);
                    Assert.InRange(update.LogicalVolume, 0u, 32_767u);
                    Assert.InRange(update.SquaredVolume, 0, 32_767);
                    Assert.InRange(update.StartLeftGain, 1, 32_767);
                    Assert.InRange(update.StartRightGain, 1, 32_767);
                    Assert.InRange(update.TargetLeftGain, 0, 32_767);
                    Assert.InRange(update.TargetRightGain, 0, 32_767);
                });
                Assert.Equal(
                    timeline.ControlUpdates.OrderBy(static update => update.MixerSampleOffset),
                    timeline.ControlUpdates);

                var finite = playback.InitialEvent.LengthMode ==
                             N64SoundToolsFxInitialEventResolver.FiniteLengthMode;
                var repeat = playback.Continuation.Classification ==
                             N64SoundToolsFxContinuationResolver.InfiniteRepeatClassification;
                finiteCount += finite ? 1 : 0;
                repeatCount += repeat ? 1 : 0;
                if (finite && playback.PointerWave.Loop != null)
                {
                    totalFiniteEffectsUsingStoredLoops++;
                }

                var envelope = playback.InitialEvent.Envelope;
                if (envelope.InitialVolumeRaw != envelope.PeakVolumeRaw ||
                    envelope.PeakVolumeRaw != envelope.SustainVolumeRaw)
                {
                    nonFlatEnvelopeEffects.Add((expected.Key, effectIndex));
                }

                if (timeline.ControlUpdates.Any(static update => update.Kind == "envelopeVolume"))
                {
                    audiblyAnimatedEnvelopeEffects.Add((expected.Key, effectIndex));
                }

                if (repeat)
                {
                    Assert.Equal("infiniteEffectRepeat", plan.Termination);
                    Assert.Equal(N64SoundToolsEffectPcmRenderer.EffectCycleLoopBasis,
                        plan.Loop!.Basis);
                    Assert.Null(timeline.StopMixerSampleOffset);
                    Assert.NotNull(timeline.RepeatMixerSampleCount);
                }
                else if (finite)
                {
                    Assert.True(plan.Termination is "finiteEffectStop" or "naturalWaveEnd");
                    Assert.Null(plan.Loop);
                    Assert.NotNull(timeline.StopMixerSampleOffset);
                    Assert.Null(timeline.RepeatMixerSampleCount);
                }
                else if (playback.PointerWave.Loop != null)
                {
                    Assert.Equal("infiniteStoredWaveLoop", plan.Termination);
                    Assert.Equal(N64SoundToolsEffectPcmRenderer.StoredWaveLoopBasis,
                        plan.Loop!.Basis);
                    Assert.Null(timeline.StopMixerSampleOffset);
                    Assert.Null(timeline.RepeatMixerSampleCount);
                }
                else
                {
                    Assert.Equal("naturalWaveEnd", plan.Termination);
                    Assert.Null(plan.Loop);
                    Assert.Null(timeline.StopMixerSampleOffset);
                    Assert.Null(timeline.RepeatMixerSampleCount);
                }

                Increment(terminationCounts, plan.Termination);
                Increment(loopBasisCounts,
                    plan.Loop?.Basis ?? N64SoundToolsEffectPcmRenderer.NoLoopBasis);
                AppendCanonical(canonical, playback, plan);
            }

            Assert.Equal(expected.EffectCount, corpus.FxBank.EffectCount);
            Assert.Equal(expected.FiniteEffectCount, finiteCount);
            Assert.Equal(expected.RepeatEffectCount, repeatCount);
            Assert.Equal(expected.TerminationHistogram, Histogram(terminationCounts));
            Assert.Equal(expected.LoopBasisHistogram, Histogram(loopBasisCounts));
            var timelineSha256 = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(canonical.ToString())));
            Assert.Equal(expected.TimelineSha256, timelineSha256);
            Assert.Equal(expected.GetRateSha256,
                SliceSha256(corpus.Boot, expected.GetRateOffset, 0x120));
            Assert.Equal(CommonGetVolSha256,
                SliceSha256(corpus.Boot, expected.GetVolOffset, 0x48));
            Assert.Equal(CommonEqualPowerSha256,
                SliceSha256(corpus.Boot, expected.EqualPowerOffset, 0x100));

            totalEffects += corpus.FxBank.EffectCount;
            totalFiniteEffects += finiteCount;
            totalStoredLoopPlans += loopBasisCounts.GetValueOrDefault(
                N64SoundToolsEffectPcmRenderer.StoredWaveLoopBasis);
            totalRepeatPlans += loopBasisCounts.GetValueOrDefault(
                N64SoundToolsEffectPcmRenderer.EffectCycleLoopBasis);
        }

        Assert.Equal(1_680, totalEffects);
        Assert.Equal(1_340, totalFiniteEffects);
        Assert.Equal(28, totalFiniteEffectsUsingStoredLoops);
        Assert.Equal(331, totalStoredLoopPlans);
        Assert.Equal(1, totalRepeatPlans);
        Assert.Equal(14, nonFlatEnvelopeEffects.Count);
        Assert.All(nonFlatEnvelopeEffects,
            static effect => Assert.Equal("thps1", effect.BuildKey));
        Assert.Equal(("thps1", 134), Assert.Single(audiblyAnimatedEnvelopeEffects));
    }

    [CorpusFact]
    public void RepresentativeEffects_RenderToExactStereoPcmAndWavMetadata()
    {
        using var temp = new TempDirectory();
        foreach (var expected in RepresentativeEffects)
        {
            var build = Assert.Single(Builds, item => item.Key == expected.BuildKey);
            var corpus = LoadCorpus(build);
            var playback = N64SoundToolsEffectPlaybackResolver.Resolve(
                corpus.FxBank,
                corpus.PointerBank,
                expected.EffectIndex,
                corpus.MixerRateHz);
            var wave = playback.PointerWave;
            var encoded = corpus.WaveData.AsSpan((int)wave.WaveBase, (int)wave.WaveLength);
            var decoded = N64AdpcmDecoder.Decode(encoded, wave.Book);
            var rendered = N64SoundToolsEffectPcmRenderer.Render(
                decoded,
                playback,
                TestContext.Current.CancellationToken);

            Assert.Equal(N64SoundToolsEffectPcmRenderer.RenderBasis, rendered.Basis);
            Assert.Equal(N64SoundToolsEffectPcmRenderer.Fidelity, rendered.Fidelity);
            Assert.Equal(expected.PointerWaveIndex, playback.PointerWaveIndex);
            Assert.Equal(expected.DecodedFrames, decoded.Length);
            Assert.Equal(expected.StoredLoopStart, wave.Loop?.Start);
            Assert.Equal(expected.StoredLoopEndExclusive, wave.Loop?.End);
            Assert.Equal(N64SoundToolsFxInitialEventResolver.FiniteLengthMode,
                playback.InitialEvent.LengthMode);
            Assert.Equal(expected.LengthRaw, playback.InitialEvent.LengthRaw);
            Assert.Equal(expected.ContinuationClassification,
                playback.Continuation.Classification);
            Assert.Equal(63, playback.ControlTimeline.RuntimePan);
            Assert.Equal(expected.ActiveCallbackCount,
                playback.ControlTimeline.ActiveCallbackCount);
            Assert.Equal(expected.StopMixerSampleOffset,
                playback.ControlTimeline.StopMixerSampleOffset);
            Assert.Equal(expected.RepeatMixerSampleCount,
                playback.ControlTimeline.RepeatMixerSampleCount);
            Assert.Equal(expected.SettledMixerSampleOffset,
                playback.ControlTimeline.SettledMixerSampleOffset);
            Assert.Equal(expected.ControlUpdateCount,
                playback.ControlTimeline.ControlUpdates.Count);
            Assert.Equal(expected.SampleRateHz, rendered.SampleRateHz);
            Assert.Equal(2, rendered.ChannelCount);
            Assert.Equal(expected.OutputFrames, rendered.Plan.OutputSampleFrameCount);
            Assert.Equal(expected.Termination, rendered.Plan.Termination);
            Assert.Equal(expected.LoopStart, rendered.Plan.Loop?.StartSampleFrame);
            Assert.Equal(expected.LoopEndExclusive, rendered.Plan.Loop?.EndSampleFrameExclusive);
            Assert.Equal(expected.LoopBasis, rendered.Plan.Loop?.Basis);
            Assert.Equal(expected.PcmSha256, ComputePcmSha256(rendered.InterleavedPcm16));

            var output = Path.Combine(temp.DirectoryPath,
                $"{expected.BuildKey}-{expected.EffectIndex}.wav");
            Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelection(
                corpus.RomPath,
                null,
                null,
                expected.EffectIndex,
                null,
                output,
                TestContext.Current.CancellationToken));
            AssertRenderedWav(output, expected, rendered.InterleavedPcm16);
        }
    }

    private LoadedCorpus LoadCorpus(BuildExpected expected)
    {
        var romPath = paths.FindSampleFile(expected.Build, expected.Rom);
        Assert.SkipWhen(romPath == null, $"{expected.Build} ROM sample not available");
        var rom = File.ReadAllBytes(romPath);
        Assert.True(N64AssetCarver.TryCarve(rom, out var assets));
        var boot = Assert.Single(assets,
            static asset => asset.Path == N64AssetCarver.BootAssetPath).Data;
        var runtime = N64SoundToolsRuntimeProfileResolver.Resolve(rom, boot);
        Assert.Equal(22_047u, runtime.MixerProfile.AiFrequencyReturnHz);
        var waveSources = N64SoundToolsInputResolver.SelectCarvedPair(assets);
        var fxSources = N64SoundToolsFxInputResolver.SelectCarvedSources(assets);
        Assert.True(waveSources.PointerData.AsSpan().SequenceEqual(fxSources.PointerData));
        var bank = N64SoundToolsBank.Parse(waveSources.PointerData, waveSources.WaveData);
        return new LoadedCorpus(
            romPath,
            boot,
            waveSources.WaveData,
            bank.PointerBank,
            fxSources.FxBank,
            runtime.MixerProfile.AiFrequencyReturnHz);
    }

    private static void AppendCanonical(
        StringBuilder canonical,
        N64SoundToolsEffectPlayback playback,
        N64SoundToolsEffectRenderPlan plan)
    {
        var timeline = playback.ControlTimeline;
        canonical.AppendFormat(
            CultureInfo.InvariantCulture,
            "{0}:{1}:{2}:{3}:{4}:{5}:{6}:{7}:{8}:{9}:{10}:{11}:{12}:{13}:{14}:{15}",
            playback.EffectIndex,
            playback.PointerWaveIndex,
            playback.InitialEvent.LengthMode,
            playback.InitialEvent.LengthRaw,
            playback.Continuation.Classification,
            playback.NearestWavRateHz,
            plan.OutputSampleFrameCount,
            plan.Termination,
            plan.Loop?.StartSampleFrame.ToString(CultureInfo.InvariantCulture) ?? "-",
            plan.Loop?.EndSampleFrameExclusive.ToString(CultureInfo.InvariantCulture) ?? "-",
            plan.Loop?.Basis ?? "-",
            timeline.RuntimePan,
            timeline.ActiveCallbackCount?.ToString(CultureInfo.InvariantCulture) ?? "-",
            timeline.StopMixerSampleOffset?.ToString(CultureInfo.InvariantCulture) ?? "-",
            timeline.RepeatMixerSampleCount?.ToString(CultureInfo.InvariantCulture) ?? "-",
            timeline.SettledMixerSampleOffset?.ToString(CultureInfo.InvariantCulture) ?? "-");
        foreach (var update in timeline.ControlUpdates)
        {
            canonical.AppendFormat(
                CultureInfo.InvariantCulture,
                ":{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10}",
                update.CallbackOffset,
                update.ChannelFrameFixed,
                update.MixerSampleOffset,
                update.EnvelopeVolume,
                update.LogicalVolume,
                update.SquaredVolume,
                update.StartLeftGain,
                update.StartRightGain,
                update.TargetLeftGain,
                update.TargetRightGain,
                update.Kind);
        }

        canonical.Append('\n');
    }

    private static void AssertRenderedWav(
        string path,
        RepresentativeExpected expected,
        short[] renderedPcm)
    {
        var wav = File.ReadAllBytes(path);
        Assert.Equal("RIFF"u8.ToArray(), wav[..4]);
        Assert.Equal(wav.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal(expected.SampleRateHz,
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(expected.SampleRateHz * 4,
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data"u8.ToArray(), wav[36..40]);
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40));
        Assert.Equal(expected.OutputFrames * 2 * sizeof(short), dataSize);
        Assert.Equal(expected.PcmSha256,
            Convert.ToHexString(SHA256.HashData(wav.AsSpan(44, dataSize))));
        Assert.True(wav.AsSpan(44, dataSize).SequenceEqual(ToLittleEndianBytes(renderedPcm)));

        var smplOffset = 44 + dataSize;
        if (expected.LoopStart == null)
        {
            Assert.Equal(smplOffset, wav.Length);
            return;
        }

        Assert.Equal("smpl"u8.ToArray(), wav[smplOffset..(smplOffset + 4)]);
        Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(smplOffset + 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(smplOffset + 36)));
        Assert.Equal((uint)expected.LoopStart.Value,
            BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(smplOffset + 52)));
        Assert.Equal((uint)(expected.LoopEndExclusive!.Value - 1),
            BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(smplOffset + 56)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(smplOffset + 64)));
        Assert.Equal(smplOffset + 68, wav.Length);
    }

    private static string ComputePcmSha256(short[] pcm)
    {
        return Convert.ToHexString(SHA256.HashData(ToLittleEndianBytes(pcm)));
    }

    private static byte[] ToLittleEndianBytes(short[] pcm)
    {
        var bytes = new byte[checked(pcm.Length * sizeof(short))];
        for (var index = 0; index < pcm.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * sizeof(short)), pcm[index]);
        }

        return bytes;
    }

    private static string SliceSha256(byte[] data, int offset, int length)
    {
        return Convert.ToHexString(SHA256.HashData(data.AsSpan(offset, length)));
    }

    private static void Increment(Dictionary<string, int> counts, string key)
    {
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }

    private static string Histogram(Dictionary<string, int> counts)
    {
        return string.Join(',',
            counts.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => $"{pair.Key}:{pair.Value}"));
    }

    private sealed record BuildExpected(
        string Key,
        string Build,
        string Rom,
        int EffectCount,
        int FiniteEffectCount,
        int RepeatEffectCount,
        string TerminationHistogram,
        string LoopBasisHistogram,
        string TimelineSha256,
        int GetRateOffset,
        string GetRateSha256,
        int GetVolOffset,
        int EqualPowerOffset);

    private sealed record RepresentativeExpected(
        string BuildKey,
        int EffectIndex,
        int PointerWaveIndex,
        int DecodedFrames,
        uint? StoredLoopStart,
        uint? StoredLoopEndExclusive,
        int LengthRaw,
        string ContinuationClassification,
        int ActiveCallbackCount,
        long? StopMixerSampleOffset,
        long? RepeatMixerSampleCount,
        long SettledMixerSampleOffset,
        int ControlUpdateCount,
        int SampleRateHz,
        int OutputFrames,
        string Termination,
        int? LoopStart,
        int? LoopEndExclusive,
        string? LoopBasis,
        string PcmSha256);

    private sealed record LoadedCorpus(
        string RomPath,
        byte[] Boot,
        byte[] WaveData,
        N64SoundToolsPointerBank PointerBank,
        N64SoundToolsFxBank FxBank,
        uint MixerRateHz);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            DirectoryPath = Path.Combine(
                Path.GetTempPath(),
                "nmt-n64-effect-render-corpus-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }

        public string DirectoryPath { get; }

        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, true);
            }
        }
    }
}