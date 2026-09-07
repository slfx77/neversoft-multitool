using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64SfxCueReferencePlaybackCorpusTests(TestPaths paths)
{
    public static TheoryData<string, string, int, int, int, int, int, int, int, int>
        CuePlaybackCorpus() => new()
    {
        {
            "Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64",
            589, 34, 48, 187, 179, 373, 1, 0
        },
        {
            "Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)",
            "Tony Hawk's Pro Skater 3 (USA).z64",
            510, 30, 32, 155, 189, 339, 0, 0
        },
        {
            "Spider-Man (2000-11-21, N64 - Final)",
            "Spider-Man (USA).z64",
            1_696, 233, 0, 253, 162, 992, 2, 2
        }
    };

    [CorpusTheory]
    [MemberData(nameof(CuePlaybackCorpus))]
    public void AuditedRoms_EveryCueClassifiesAndOneFixedCueMatchesDirectEffectWav(
        string build,
        string romName,
        int expectedFixed,
        int expectedNoPlay,
        int expectedLiveState,
        int expectedDistinctEffects,
        int expectedFlaggedFixed,
        int expectedUnityVolume,
        int expectedZeroVolume,
        int expectedAppliedZeroVolume)
    {
        var romPath = paths.FindSampleFile(build, romName);
        Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");
        var rom = File.ReadAllBytes(romPath!);
        Assert.True(N64AssetCarver.TryCarve(rom, out var assets));
        var boot = Assert.Single(
            assets,
            static asset => asset.Path == N64AssetCarver.BootAssetPath).Data;
        var fxSources = N64SoundToolsFxInputResolver.SelectCarvedSources(assets);
        Assert.True(N64CompiledSfxAliasMapResolver.TryResolve(
            boot,
            fxSources.FxBank.EffectCount,
            out var aliasMap));
        var cueBanks = N64SfxInspectCommand.SelectCarvedBanks(assets);

        var resolutions = cueBanks
            .SelectMany(source => source.Bank.Records.Select(record =>
                N64SfxCueReferencePlaybackResolver.Resolve(
                    source.Source,
                    source.Bank,
                    record.Index,
                    aliasMap!)))
            .ToArray();
        Assert.Equal(expectedFixed, resolutions.Count(static item =>
            item.AliasResolution.Status == N64CompiledSfxAliasMapResolver.ResolvedStatus));
        Assert.Equal(expectedNoPlay, resolutions.Count(static item =>
            item.AliasResolution.Status ==
            N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus));
        Assert.Equal(expectedLiveState, resolutions.Count(static item =>
            item.AliasResolution.Status == N64CompiledSfxAliasMapResolver.DynamicOverrideStatus));
        Assert.DoesNotContain(resolutions, static item =>
            item.AliasResolution.Status == N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus);
        Assert.Equal(expectedFixed + expectedNoPlay + expectedLiveState, resolutions.Length);
        Assert.Equal(expectedDistinctEffects, resolutions
            .Where(static item => item.IsRenderable)
            .Select(static item => item.RequireEffectIndex())
            .Distinct()
            .Count());
        Assert.Equal(expectedFlaggedFixed, resolutions.Count(static item =>
            item.IsRenderable && item.AliasResolution.RoutingFlagsRaw != 0));
        Assert.All(resolutions, static item => Assert.NotEqual(0, item.Cue.FalloffRaw));
        Assert.Equal(expectedUnityVolume,
            resolutions.Count(static item => item.Cue.VolumeRaw == 0x1000));
        Assert.Equal(expectedZeroVolume,
            resolutions.Count(static item => item.Cue.VolumeRaw == 0));
        Assert.Equal(expectedAppliedZeroVolume,
            resolutions.Count(static item => item.EffectScaleOverride == 0));
        Assert.DoesNotContain(resolutions, static item =>
            item.EffectScaleOverride.HasValue && item.EffectScaleOverride != 0);
        Assert.DoesNotContain(
            resolutions.Where(static item => item.Cue.VolumeRaw != 0),
            static item => item.EffectScaleOverride.HasValue);
        Assert.All(
            resolutions.Where(static item => item.EffectScaleOverride == 0),
            static item =>
            {
                Assert.Equal(0, item.Cue.VolumeRaw);
                Assert.Equal(
                    N64SfxCueReferencePlaybackResolver.ExactZeroVolumeApplicationBasis,
                    item.CueVolumeApplicationBasis);
                Assert.Equal(
                    N64SfxCueReferencePlaybackResolver.ExactZeroVolumeAppliedCueFields,
                    item.AppliedCueFields);
                Assert.Equal(
                    N64SfxCueReferencePlaybackResolver.ExactZeroVolumeUnappliedCueFields,
                    item.UnappliedCueFields);
            });
        Assert.All(
            resolutions.Where(static item => !item.EffectScaleOverride.HasValue),
            static item => Assert.Equal(
                N64SfxCueReferencePlaybackResolver.CueVolumeNotAppliedBasis,
                item.CueVolumeApplicationBasis));
        Assert.All(resolutions.Where(static item => item.IsRenderable), item =>
        {
            Assert.InRange(item.RequireEffectIndex(), 0, fxSources.FxBank.EffectCount - 1);
            Assert.Equal(N64SfxCueReferencePlaybackResolver.ResolutionBasis, item.Basis);
            Assert.Equal(N64SfxCueReferencePlaybackResolver.Fidelity, item.Fidelity);
            Assert.Equal(
                item.EffectScaleOverride == 0 ? "aliasRaw,volumeRaw" : "aliasRaw",
                item.AppliedCueFields);
        });

        if (expectedAppliedZeroVolume != 0)
        {
            Assert.Equal(285,
                resolutions.Count(static item => item.Cue.VolumeRaw > 0x1000));
            Assert.Equal(14_192, resolutions.Max(static item => item.Cue.VolumeRaw));
            var exact = Assert.Single(
                resolutions,
                static item => item.Cue.Index == 49 && item.EffectScaleOverride == 0);
            var source = Assert.Single(
                cueBanks,
                item => item.Source == exact.CueSource);
            var missingHandoffEvidence = aliasMap! with
            {
                PinnedEvidenceRanges = aliasMap!.PinnedEvidenceRanges
                    .Where(static item => item.Offset !=
                        N64CompiledSfxAliasMapResolver.SpiderManHandleVolumeSetterOffset)
                    .ToArray()
            };
            var wrongEvidence = N64SfxCueReferencePlaybackResolver.Resolve(
                source.Source,
                source.Bank,
                exact.Cue.Index,
                missingHandoffEvidence);
            Assert.Null(wrongEvidence.EffectScaleOverride);
            Assert.Equal(N64SfxCueReferencePlaybackResolver.CueVolumeNotAppliedBasis,
                wrongEvidence.CueVolumeApplicationBasis);

            var wrongSource = N64SfxCueReferencePlaybackResolver.Resolve(
                source.Source.ToUpperInvariant(),
                source.Bank,
                exact.Cue.Index,
                aliasMap!);
            Assert.Null(wrongSource.EffectScaleOverride);
        }

        var runtime = N64SoundToolsRuntimeProfileResolver.Resolve(rom, boot);
        var waveSources = N64SoundToolsInputResolver.SelectCarvedPair(assets);
        var soundBank = N64SoundToolsBank.Parse(
            waveSources.PointerData,
            waveSources.WaveData);
        var representative = resolutions
            .Where(static item =>
                item.IsRenderable && item.AliasResolution.RoutingFlagsRaw != 0)
            .Select(item =>
            {
                var playback = N64SoundToolsEffectPlaybackResolver.Resolve(
                    fxSources.FxBank,
                    soundBank.PointerBank,
                    item.RequireEffectIndex(),
                    runtime.MixerProfile.AiFrequencyReturnHz);
                var wave = playback.PointerWave;
                var decodedFrameCount = checked((int)(
                    wave.WaveLength / N64AdpcmDecoder.FrameSize *
                    N64AdpcmDecoder.SamplesPerFrame));
                var plan = N64SoundToolsEffectPcmRenderer.CreatePlan(
                    playback,
                    decodedFrameCount);
                return new Candidate(item, playback, plan.OutputSampleFrameCount);
            })
            .Where(static item =>
                !item.Playback.VelocitySilencedByPitchLimit && item.OutputFrames > 0)
            .OrderBy(static item => item.OutputFrames)
            .ThenBy(static item => item.Reference.CueSource, StringComparer.Ordinal)
            .ThenBy(static item => item.Reference.Cue.Index)
            .First();

        using var temp = new TempDirectory();
        var cueOutput = Path.Combine(temp.Path, "cue.wav");
        var effectOutput = Path.Combine(temp.Path, "effect.wav");
        Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelectionWithCue(
            romPath!,
            wavePath: null,
            waveIndex: null,
            effectIndex: null,
            representative.Reference.CueSource,
            representative.Reference.Cue.Index,
            sampleRate: null,
            cueOutput,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelection(
            romPath!,
            wavePath: null,
            waveIndex: null,
            effectIndex: representative.Reference.RequireEffectIndex(),
            sampleRate: null,
            effectOutput,
            TestContext.Current.CancellationToken));
        Assert.Equal(File.ReadAllBytes(effectOutput), File.ReadAllBytes(cueOutput));

        if (expectedAppliedZeroVolume != 0)
        {
            var exactZeroReferences = resolutions
                .Where(static item => item.EffectScaleOverride == 0)
                .OrderBy(static item => item.Cue.Index)
                .ToArray();
            Assert.Equal(
                ExactZeroVolumeOutputs.Select(static item => item.CueIndex),
                exactZeroReferences.Select(static item => item.Cue.Index));

            foreach (var expected in ExactZeroVolumeOutputs)
            {
                var reference = Assert.Single(
                    exactZeroReferences,
                    item => item.Cue.Index == expected.CueIndex);
                Assert.Equal("sfx/032.sfx.n64", reference.CueSource);
                Assert.Equal(expected.EffectIndex, reference.RequireEffectIndex());
                Assert.Equal(0u, reference.AliasResolution.RoutingFlagsRaw);

                var zeroCueOutput = Path.Combine(
                    temp.Path,
                    $"zero-cue-{expected.CueIndex}.wav");
                var directOutput = Path.Combine(
                    temp.Path,
                    $"zero-cue-{expected.CueIndex}-direct.wav");
                Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelectionWithCue(
                    romPath!,
                    wavePath: null,
                    waveIndex: null,
                    effectIndex: null,
                    reference.CueSource,
                    reference.Cue.Index,
                    sampleRate: null,
                    zeroCueOutput,
                    TestContext.Current.CancellationToken));
                Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelection(
                    romPath!,
                    wavePath: null,
                    waveIndex: null,
                    effectIndex: reference.RequireEffectIndex(),
                    sampleRate: null,
                    directOutput,
                    TestContext.Current.CancellationToken));

                var zeroWav = File.ReadAllBytes(zeroCueOutput);
                var directWav = File.ReadAllBytes(directOutput);
                Assert.Equal(expected.OutputSha256, Hash(zeroWav));
                Assert.Equal(expected.PreviousDirectSha256, Hash(directWav));
                Assert.False(directWav.AsSpan().SequenceEqual(zeroWav));
                Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(zeroWav.AsSpan(22)));
                Assert.Equal(11_679,
                    BinaryPrimitives.ReadInt32LittleEndian(zeroWav.AsSpan(24)));
                Assert.Equal(expected.OutputFrames * sizeof(short) * 2,
                    BinaryPrimitives.ReadInt32LittleEndian(zeroWav.AsSpan(40)));
                var pcm = zeroWav.AsSpan(44);
                Assert.Equal(expected.OutputFrames * sizeof(short) * 2, pcm.Length);
                var nonzeroSamples = 0;
                for (var offset = 0; offset < pcm.Length; offset += sizeof(short))
                {
                    var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm[offset..]);
                    Assert.InRange((int)sample, -1, 1);
                    if (sample != 0)
                        nonzeroSamples++;
                }

                Assert.Equal(expected.NonzeroPcmSamples, nonzeroSamples);
            }
        }

        var wrongCaseOutput = Path.Combine(temp.Path, "wrong-case.wav");
        Assert.Equal(1, N64AudioDecodeCommand.ExecuteSelectionWithCue(
            romPath!,
            wavePath: null,
            waveIndex: null,
            effectIndex: null,
            representative.Reference.CueSource.ToUpperInvariant(),
            representative.Reference.Cue.Index,
            sampleRate: null,
            wrongCaseOutput,
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(wrongCaseOutput));

        var noPlay = resolutions.First(static item =>
            item.AliasResolution.Status ==
            N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus);
        var noPlayOutput = Path.Combine(temp.Path, "no-play.wav");
        Assert.Equal(1, N64AudioDecodeCommand.ExecuteSelectionWithCue(
            romPath!,
            wavePath: null,
            waveIndex: null,
            effectIndex: null,
            noPlay.CueSource,
            noPlay.Cue.Index,
            sampleRate: null,
            noPlayOutput,
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(noPlayOutput));

        if (expectedLiveState != 0)
        {
            var stateKinds = resolutions
                .Where(static item => item.AliasResolution.Status ==
                    N64CompiledSfxAliasMapResolver.DynamicOverrideStatus)
                .GroupBy(static item => item.AliasResolution.CompiledTargetRaw.HasValue)
                .Select(static group => group.First())
                .ToArray();
            foreach (var liveState in stateKinds)
            {
                var liveStateOutput = Path.Combine(
                    temp.Path,
                    $"live-state-{liveState.Cue.Index}.wav");
                Assert.Equal(1, N64AudioDecodeCommand.ExecuteSelectionWithCue(
                    romPath!,
                    wavePath: null,
                    waveIndex: null,
                    effectIndex: null,
                    liveState.CueSource,
                    liveState.Cue.Index,
                    sampleRate: null,
                    liveStateOutput,
                    TestContext.Current.CancellationToken));
                Assert.False(File.Exists(liveStateOutput));
            }
        }
    }

    private sealed record Candidate(
        N64SfxCueReferencePlayback Reference,
        N64SoundToolsEffectPlayback Playback,
        int OutputFrames);

    private static readonly ExactZeroVolumeOutput[] ExactZeroVolumeOutputs =
    [
        new(
            49,
            20,
            3_509,
            4,
            "42F71B7DCC6C48A73A45E59CDC01FA34F5F0F33C57A24DB7BAEEA8A55B3756AA",
            "1D8D50D6C126838D0A0345B998C0D33016A660621D58CE36A835F6219C664220"),
        new(
            50,
            19,
            7_993,
            0,
            "8FF0DCB96330AA607D74BF9A0836B414EAED21DFDA0E2EE4AA99594548EBBC3A",
            "5D370E0D845C1460423586789461923E223093088BD22D37A2C7DC13144D15C2")
    ];

    private static string Hash(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));

    private sealed record ExactZeroVolumeOutput(
        int CueIndex,
        int EffectIndex,
        int OutputFrames,
        int NonzeroPcmSamples,
        string OutputSha256,
        string PreviousDirectSha256);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-n64-cue-reference-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
