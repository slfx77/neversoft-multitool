using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64RomAudioCatalogCorpusTests(TestPaths paths)
{
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly BuildExpected[] Builds =
    [
        new("thps1", "Tony Hawk's Pro Skater (2000-2-29, N64 - Final)", "Tony Hawk's Pro Skater (USA).z64",
            N64SoundToolsRuntimeProfileResolver.Thps1BootSha256, 143, 178, 0, 0, 0),
        new("thps2", "Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)", "Tony Hawk's Pro Skater 2 (USA).z64",
            N64SoundToolsRuntimeProfileResolver.Thps2BootSha256, 379, 322, 589, 34, 48),
        new("thps3", "Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)", "Tony Hawk's Pro Skater 3 (USA).z64",
            N64SoundToolsRuntimeProfileResolver.Thps3BootSha256, 257, 186, 510, 30, 32),
        new("spiderman", "Spider-Man (2000-11-21, N64 - Final)", "Spider-Man (USA).z64",
            N64SoundToolsRuntimeProfileResolver.SpiderManBootSha256, 996, 994, 1696, 233, 0)
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CorpusFact]
    public void FourAuditedRoms_CatalogPinsAllEffectsCuesAndExactBankProvenanceWithoutRendering()
    {
        var totalEffects = 0;
        var totalWaves = 0;
        var totalCues = 0;
        var totalCueBanks = 0;
        var totalLoopPlans = 0;
        var totalSilentReferences = 0;
        foreach (var expected in Builds)
        {
            var rom = File.ReadAllBytes(FindRom(expected));
            var catalog = N64RomAudioCatalog.Open(rom, Token);
            var entries = catalog.Enumerate(Token);
            Assert.Equal(Hash(rom), catalog.Identity.RomSha256);
            Assert.Equal(rom.Length, catalog.Identity.RomLength);
            Assert.Equal(expected.BootSha256, catalog.Identity.RuntimeProfile.BootSha256);
            Assert.Equal(22_047u, catalog.Identity.RuntimeProfile.MixerProfile.AiFrequencyReturnHz);
            Assert.Equal(expected.Key != "thps1", catalog.HasPinnedCueMap);
            Assert.Equal(entries.Count, entries.Select(entry => entry.Id).Distinct().Count());
            Assert.Equal(entries.Count,
                entries.Select(entry => entry.OutputRelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(entries, entry =>
            {
                Assert.Equal(catalog.Identity.RomSha256, entry.Id.RomSha256);
                Assert.False(Path.IsPathRooted(entry.OutputRelativePath));
                Assert.DoesNotContain("..", entry.OutputRelativePath.Split(PathSeparators));
            });

            // Independently select and parse the existing raw banks. This gate
            // compares metadata/plans only; it intentionally calls no PCM decoder.
            Assert.True(N64AssetCarver.TryCarve(rom, out var assets));
            var waveSources = N64SoundToolsInputResolver.SelectCarvedPair(assets);
            var fxSources = N64SoundToolsFxInputResolver.SelectCarvedSources(assets);
            var bank = N64SoundToolsBank.Parse(waveSources.PointerData, waveSources.WaveData);
            Assert.Equal(waveSources.PointerData, fxSources.PointerData);
            Assert.Equal(waveSources.PointerSource, catalog.Identity.PointerSource);
            Assert.Equal(waveSources.WaveSource, catalog.Identity.WaveSource);
            Assert.Equal(fxSources.FxBankSource, catalog.Identity.FxSource);
            Assert.Equal(expected.Waves, bank.PointerBank.Waves.Count);
            var effects = entries.Where(entry => entry.Id.Kind == N64RomAudioEntryKind.Effect).ToArray();
            Assert.Equal(expected.Effects, effects.Length);
            Assert.Equal(Enumerable.Range(0, expected.Effects), effects.Select(entry => entry.Id.Index));
            foreach (var entry in effects)
            {
                Token.ThrowIfCancellationRequested();
                var playback = N64SoundToolsEffectPlaybackResolver.Resolve(fxSources.FxBank,
                    bank.PointerBank, entry.Id.Index, 22_047);
                var wave = playback.PointerWave;
                var decodedFrames =
                    checked((int)(wave.WaveLength / N64AdpcmDecoder.FrameSize * N64AdpcmDecoder.SamplesPerFrame));
                var plan = N64SoundToolsEffectPcmRenderer.CreatePlan(playback, decodedFrames);
                Assert.Equal(N64RomAudioEntryStatus.Playable, entry.Status);
                Assert.True(entry.IsPlayable);
                Assert.Equal(entry.Id.Index, entry.EffectIndex);
                Assert.Equal(playback.PointerWaveIndex, entry.PointerWaveIndex);
                Assert.Equal(playback.NearestWavRateHz, entry.SampleRateHz);
                Assert.Equal(plan.OutputSampleFrameCount, entry.OutputSampleFrameCount);
                Assert.Equal(checked((int)wave.WaveLength), entry.EncodedBytes);
                Assert.Equal(2, entry.ChannelCount);
                Assert.Equal((double)plan.OutputSampleFrameCount / playback.NearestWavRateHz, entry.DurationSeconds);
                if (plan.Loop != null)
                {
                    totalLoopPlans++;
                }
            }

            var cueSources = N64SfxInspectCommand.SelectCarvedBanks(assets);
            var cues = entries.Where(entry => entry.Id.Kind == N64RomAudioEntryKind.Cue).ToArray();
            Assert.Equal(expected.Fixed + expected.NoPlay + expected.LiveState, cues.Length);
            Assert.Equal(expected.Fixed, cues.Count(entry => entry.Status == N64RomAudioEntryStatus.Playable));
            Assert.Equal(expected.NoPlay, cues.Count(entry => entry.Status == N64RomAudioEntryStatus.ExplicitNoPlay));
            Assert.Equal(expected.LiveState,
                cues.Count(entry => entry.Status == N64RomAudioEntryStatus.RuntimeStateRequired));
            foreach (var source in cueSources)
            {
                var matching = cues.Where(entry => entry.Id.CueSource == source.Source).ToArray();
                Assert.Equal(source.Bank.Records.Count, matching.Length);
                foreach (var entry in matching)
                {
                    Assert.Equal(source.Bank.SerializedSha256, entry.CueBankSha256);
                    Assert.Equal(source.Bank.Records[entry.Id.Index].AliasRaw, entry.CueAliasRaw);
                    Assert.Equal(entry.Id, catalog.GetCue(source.Source, entry.Id.Index, Token).Id);
                }
            }

            Assert.All(cues.Where(entry => !entry.IsPlayable), entry =>
                Assert.False(string.IsNullOrWhiteSpace(entry.UnavailableReason)));
            totalEffects += effects.Length;
            totalWaves += bank.PointerBank.Waves.Count;
            totalCues += cues.Length;
            totalCueBanks += cueSources.Count;
            totalSilentReferences += cues.Count(entry => entry.IsSilentReference);
            Assert.Equal(entries.Select(entry => entry.Id), catalog.Enumerate(Token).Select(entry => entry.Id));
        }

        Assert.Equal(1_680, totalEffects);
        Assert.Equal(1_775, totalWaves);
        Assert.Equal(3_172, totalCues);
        Assert.Equal(83, totalCueBanks);
        Assert.Equal(332, totalLoopPlans); // 331 stored-wave plans plus one logical repeat-cycle plan.
        Assert.Equal(2, totalSilentReferences);
    }

    [CorpusTheory]
    [InlineData("thps1", 134, 11024, 12881, false,
        "6BD7C0604383A5A63217467EAD1321F0FB6134ADF2F1376516911563C5A7B497")]
    [InlineData("thps2", 35, 22047, 29440, false,
        "1F2ACC6D01FEE6528D9EE95A28FA5ACF3E1E6D484950FB97A94C74813D2A6E8B")]
    [InlineData("thps3", 11, 22047, 7360, false,
        "1C0D8DA3840E6A547D200B4E461C39B4D8216784AEF8AD157397C744606C7448")]
    [InlineData("spiderman", 59, 11679, 21736, true,
        "872E23B08411FE2472C7B531C22078DC908722EC579CDF45873727E71AD408EF")]
    public void RepresentativeEffects_ServiceAndCliHaveExactWavByteParityAndPriorPcmGoldens(
        string key, int effectIndex, int rate, int frames, bool hasLoop, string pcmSha256)
    {
        var romPath = FindRom(Assert.Single(Builds, build => build.Key == key));
        var catalog = N64RomAudioCatalog.Open(romPath, Token);
        var selected = catalog.GetEffect(effectIndex, Token);
        var result = catalog.Render(selected.Id, Token);
        Assert.Equal(selected.Id, result.Entry.Id);
        Assert.Equal(rate, result.Rendered.SampleRateHz);
        Assert.Equal(frames, result.Rendered.Plan.OutputSampleFrameCount);
        Assert.Equal(2, result.Rendered.ChannelCount);
        Assert.Equal(pcmSha256, PcmHash(result.Rendered.InterleavedPcm16));
        Assert.Equal(hasLoop, result.WavLoop != null);
        if (hasLoop)
        {
            Assert.Equal(new Pcm16WavLoop(0, 21735, 0), result.WavLoop);
            Assert.Equal(N64SoundToolsEffectPcmRenderer.EffectCycleLoopBasis, result.Rendered.Plan.Loop!.Basis);
        }

        using var scratch = new N64CatalogScratchDirectory();
        var serviceOutput = WriteServiceWav(scratch.Path, result);
        var cliOutput = Path.Combine(scratch.Path, "cli.wav");
        Assert.Equal(0,
            N64AudioDecodeCommand.ExecuteSelection(romPath, null, null, effectIndex, null, cliOutput, Token));
        Assert.Equal(File.ReadAllBytes(serviceOutput), File.ReadAllBytes(cliOutput));
    }

    [CorpusTheory]
    [InlineData(49, 20, 3509, 4, "42F71B7DCC6C48A73A45E59CDC01FA34F5F0F33C57A24DB7BAEEA8A55B3756AA")]
    [InlineData(50, 19, 7993, 0, "8FF0DCB96330AA607D74BF9A0836B414EAED21DFDA0E2EE4AA99594548EBBC3A")]
    public void SpiderManExactZeroVolumeCues_RetainSilentReferenceAndCliByteParity(
        int cueIndex, int effectIndex, int frames, int expectedNonzeroSamples, string wavSha256)
    {
        var romPath = FindRom(Assert.Single(Builds, build => build.Key == "spiderman"));
        var catalog = N64RomAudioCatalog.Open(romPath, Token);
        var selected = catalog.GetCue("sfx/032.sfx.n64", cueIndex, Token);
        Assert.True(selected.IsPlayable);
        Assert.True(selected.IsSilentReference);
        Assert.Equal(effectIndex, selected.EffectIndex);
        Assert.Equal("919EFA5CD4752D4426189E3DA0B8CB012C8A3AA40F8DC10600BAF851F8F945B9", selected.CueBankSha256);
        var result = catalog.Render(selected.Id, Token);
        Assert.Equal((byte)0, result.CueReference!.EffectScaleOverride);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.ExactZeroVolumeApplicationBasis,
            result.CueReference.CueVolumeApplicationBasis);
        Assert.Equal(11679, result.Rendered.SampleRateHz);
        Assert.Equal(frames, result.Rendered.Plan.OutputSampleFrameCount);
        Assert.Null(result.WavLoop);
        Assert.Equal(expectedNonzeroSamples, result.Rendered.InterleavedPcm16.Count(sample => sample != 0));
        Assert.All(result.Rendered.InterleavedPcm16, sample => Assert.InRange(sample, -1, 1));
        using var scratch = new N64CatalogScratchDirectory();
        var serviceOutput = WriteServiceWav(scratch.Path, result);
        var cliOutput = Path.Combine(scratch.Path, "cli-cue.wav");
        Assert.Equal(0, N64AudioDecodeCommand.ExecuteSelectionWithCue(romPath, null, null, null,
            "sfx/032.sfx.n64", cueIndex, null, cliOutput, Token));
        var serviceBytes = File.ReadAllBytes(serviceOutput);
        Assert.Equal(wavSha256, Hash(serviceBytes));
        Assert.Equal(serviceBytes, File.ReadAllBytes(cliOutput));
        var direct = catalog.Render(catalog.GetEffect(effectIndex, Token).Id, Token);
        Assert.NotEqual(PcmHash(result.Rendered.InterleavedPcm16), PcmHash(direct.Rendered.InterleavedPcm16));
    }

    [CorpusFact]
    public void RomEffectAndCueCli_RejectCanonicalSourceAliasesWithoutMutatingCopiedRom()
    {
        var sourcePath = FindRom(Assert.Single(Builds, build => build.Key == "spiderman"));
        using var scratch = new N64CatalogScratchDirectory();
        var copiedRom = Path.Combine(scratch.Path, "input.z64");
        File.Copy(sourcePath, copiedRom);
        var before = Hash(File.ReadAllBytes(copiedRom));
        var alias = Path.Combine(scratch.Path, ".", "input.z64");
        Assert.Equal(1, N64AudioDecodeCommand.ExecuteSelection(copiedRom, null, null, 59, null, alias, Token));
        Assert.Equal(before, Hash(File.ReadAllBytes(copiedRom)));
        Assert.Equal(1, N64AudioDecodeCommand.ExecuteSelectionWithCue(copiedRom, null, null, null,
            "sfx/032.sfx.n64", 49, null, alias, Token));
        Assert.Equal(before, Hash(File.ReadAllBytes(copiedRom)));
        Assert.Single(Directory.GetFiles(scratch.Path, "*", SearchOption.AllDirectories));
    }

    [CorpusFact]
    public void Open_RejectsRealRomRuntimeIdentityMutations()
    {
        var rom = File.ReadAllBytes(FindRom(Assert.Single(Builds, build => build.Key == "thps3")));
        foreach (var offset in new[]
                 {
                     N64SoundToolsRuntimeProfileResolver.CountryCodeRomOffset,
                     N64SoundToolsRuntimeProfileResolver.Thps3ClockRomOffset,
                     N64SoundToolsRuntimeProfileResolver.Thps3AiRoutineRomOffset
                 })
        {
            rom[offset] ^= 1;
            Assert.Throws<InvalidDataException>(() => N64RomAudioCatalog.Open(rom, Token));
            rom[offset] ^= 1;
        }
    }

    private string FindRom(BuildExpected expected)
    {
        var romPath = paths.FindSampleFile(expected.Build, expected.Rom);
        Assert.SkipWhen(romPath == null, $"{expected.Build} ROM sample not available");
        return romPath;
    }

    private static string WriteServiceWav(string directory, N64RomAudioRenderResult result)
    {
        var output = Path.Combine(directory, "service.wav");
        WavWriter.WritePcm16(output, result.Rendered.SampleRateHz, result.Rendered.ChannelCount,
            result.Rendered.InterleavedPcm16, result.WavLoop);
        return output;
    }

    private static string PcmHash(short[] pcm)
    {
        var bytes = new byte[checked(pcm.Length * 2)];
        for (var index = 0; index < pcm.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2), pcm[index]);
        }

        return Hash(bytes);
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private sealed record BuildExpected(
        string Key,
        string Build,
        string Rom,
        string BootSha256,
        int Waves,
        int Effects,
        int Fixed,
        int NoPlay,
        int LiveState);
}