using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64RomAudioCatalogTests
{
    private const string FirstCueSource = "sfx/a/common.sfx.n64";
    private const string SecondCueSource = "sfx/b/common.sfx.n64";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Fixture_BfxFramingAndStatusInputsArePinnedIndependentlyOfCatalogEnumeration()
    {
        var fixture = BuildSources();
        var bytes = fixture.FxData;
        Assert.Equal(156, bytes.Length);
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(bytes));
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8)));
        Assert.Equal(150u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)));
        int[] starts = [64, 81, 98, 115, 132];
        byte[] waves = [0, 1, 0, 0, 0];
        byte[] notes = [0x30, 0x30, 0x60, 0x7F, 0x30];
        for (var index = 0; index < starts.Length; index++)
        {
            Assert.Equal((uint)starts[index], BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(24 + index * 8)));
            Assert.Equal(0x81, bytes[starts[index]]);
            Assert.Equal(waves[index], bytes[starts[index] + 1]);
            Assert.Equal(notes[index], bytes[starts[index] + 14]);
            Assert.Equal(32, bytes[starts[index] + 15]);
            Assert.Equal(index == 4 ? 0xE2 : 0x80, bytes[starts[index] + 16]);
        }

        Assert.Equal(0, bytes[149]);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0, 2 }, bytes[150..]);
    }

    [Fact]
    public void Enumerate_ClassifiesWithoutDecodingAndKeepsExactSelectionIdentity()
    {
        var fixture = BuildSources();
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        var entries = catalog.Enumerate(Token);
        Assert.Equal(10, entries.Count);
        Assert.Equal(5, entries.Count(entry => entry.Id.Kind == N64RomAudioEntryKind.Effect));
        Assert.Equal(5, entries.Count(entry => entry.Id.Kind == N64RomAudioEntryKind.Cue));
        Assert.Equal(entries.Count, entries.Select(entry => entry.Id).Distinct().Count());
        Assert.Equal(entries.Count,
            entries.Select(entry => entry.OutputRelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(catalog.HasPinnedCueMap);
        Assert.All(entries, entry => Assert.Equal(fixture.Identity.RomSha256, entry.Id.RomSha256));

        var effect = catalog.GetEffect(0, Token);
        Assert.Equal(N64RomAudioEntryStatus.Playable, effect.Status);
        Assert.True(effect.IsPlayable);
        Assert.False(effect.IsSilentReference);
        Assert.Equal(0, effect.EffectIndex);
        Assert.Equal(0, effect.PointerWaveIndex);
        Assert.Equal(2, effect.ChannelCount);
        Assert.True(effect.OutputSampleFrameCount > 0);
        Assert.True(effect.EncodedBytes > 0);
        Assert.Equal((double)effect.OutputSampleFrameCount / effect.SampleRateHz, effect.DurationSeconds);
        Assert.Equal("effects/effect_0000.wav", effect.OutputRelativePath.Replace('\\', '/'));
        Assert.Equal(N64RomAudioEntryStatus.Playable, catalog.GetEffect(1, Token).Status);
        Assert.Equal(N64RomAudioEntryStatus.UnsupportedPlayback, catalog.GetEffect(2, Token).Status);
        Assert.Equal(N64RomAudioEntryStatus.PitchLimitSilenced, catalog.GetEffect(3, Token).Status);
        Assert.Equal(N64RomAudioEntryStatus.UnsupportedPlayback, catalog.GetEffect(4, Token).Status);

        var cue = catalog.GetCue(FirstCueSource, 0, Token);
        Assert.True(cue.IsPlayable);
        Assert.Equal(0, cue.EffectIndex);
        Assert.Equal(FirstCueSource, cue.Id.CueSource);
        Assert.Equal(0u, cue.CueAliasRaw);
        Assert.Equal(fixture.CueBanks[1].Bank.SerializedSha256, cue.CueBankSha256);
        Assert.Equal("cues/bank_000/record_0000.wav", cue.OutputRelativePath.Replace('\\', '/'));
        Assert.Equal("cues/bank_001/record_0000.wav",
            catalog.GetCue(SecondCueSource, 0, Token).OutputRelativePath.Replace('\\', '/'));
        Assert.Equal(N64RomAudioEntryStatus.ExplicitNoPlay, catalog.GetCue(FirstCueSource, 1, Token).Status);
        Assert.Equal(N64RomAudioEntryStatus.RuntimeStateRequired, catalog.GetCue(FirstCueSource, 2, Token).Status);
        Assert.Equal(N64RomAudioEntryStatus.OutsidePinnedTable, catalog.GetCue(FirstCueSource, 3, Token).Status);
        Assert.All(entries.Where(entry => !entry.IsPlayable), entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.UnavailableReason));
            Assert.Throws<InvalidDataException>(() => catalog.Render(entry.Id, Token));
        });
        if (entries is IList<N64RomAudioEntry> mutableView)
        {
            Assert.True(mutableView.IsReadOnly);
        }
    }

    [Fact]
    public void Enumerate_MalformedEncodedFrameRemainsUndecodedUntilExplicitRender()
    {
        var fixture = BuildSources();
        fixture.WaveData[0x19] = 0xD0; // Wave zero's second ADPCM frame has forbidden scale 13.
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(10, catalog.Enumerate(Token).Count);
        var effect = catalog.GetEffect(0, Token);
        Assert.True(effect.IsPlayable); // Metadata availability is deliberately not a decode guarantee.
        Assert.Throws<InvalidDataException>(() => catalog.Render(effect.Id, Token));
        Assert.True(catalog.GetEffect(1, Token).IsPlayable);
        Assert.NotEmpty(catalog.Render(catalog.GetEffect(1, Token).Id, Token).Rendered.InterleavedPcm16);
    }

    [Fact]
    public void Catalog_DetachesCallerPayloadsAndReturnedPcmDoesNotPoisonFutureRenders()
    {
        var fixture = BuildSources();
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        var selected = catalog.GetCue(FirstCueSource, 0, Token);
        var before = catalog.Render(selected.Id, Token).Rendered.InterleavedPcm16.ToArray();
        Array.Fill(fixture.PointerData, byte.MaxValue);
        Array.Fill(fixture.WaveData, byte.MaxValue);
        Array.Fill(fixture.FxData, byte.MaxValue);
        ((byte[])fixture.CueBanks[1].Bank.Records[0].RecordRaw)[8] = 0xFF;
        ((N64SfxCueRecord[])fixture.CueBanks[1].Bank.Records)[0] =
            fixture.CueBanks[1].Bank.Records[0] with { AliasRaw = uint.MaxValue };
        var second = catalog.Render(selected.Id, Token);
        Assert.Equal(before, second.Rendered.InterleavedPcm16);
        Array.Fill(second.Rendered.InterleavedPcm16, short.MaxValue);
        Assert.Equal(before, catalog.Render(selected.Id, Token).Rendered.InterleavedPcm16);
        Assert.Equal(selected.Id, catalog.GetCue(FirstCueSource, 0, Token).Id);
        Assert.Equal(0u, catalog.GetCue(FirstCueSource, 0, Token).CueAliasRaw);
    }

    [Fact]
    public void Enumerate_NoPinnedCueMapKeepsUnavailableCuesInsteadOfDroppingThem()
    {
        var fixture = BuildSources();
        var catalog = fixture.Open(false, TestContext.Current.CancellationToken);
        Assert.False(catalog.HasPinnedCueMap);
        var cues = catalog.Enumerate(Token).Where(entry => entry.Id.Kind == N64RomAudioEntryKind.Cue).ToArray();
        Assert.Equal(5, cues.Length);
        Assert.All(cues, entry =>
        {
            Assert.Equal(N64RomAudioEntryStatus.NoPinnedCueMap, entry.Status);
            Assert.False(entry.IsPlayable);
            Assert.Throws<InvalidDataException>(() => catalog.Render(entry.Id, Token));
        });
        Assert.True(catalog.GetEffect(0, Token).IsPlayable);
    }

    [Theory]
    [InlineData("pointer")]
    [InlineData("wave")]
    [InlineData("fx")]
    public void Factory_RejectsMalformedSourceBanksBeforeCatalogPublication(string part)
    {
        var fixture = BuildSources();
        fixture = part switch
        {
            "pointer" => fixture with { PointerData = [0, 0, 0, 0] },
            "wave" => fixture with { WaveData = [0, 0, 0, 0] },
            _ => fixture with { FxData = [0, 0, 0, 0] }
        };
        Assert.Throws<InvalidDataException>(() => fixture.Open(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DuplicateExactCueSourcesRejectCueSelectionWithoutDisablingIndependentEffects()
    {
        var fixture = BuildSources();
        fixture.CueBanks[0] = fixture.CueBanks[1];
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(catalog.GetEffect(0, Token).IsPlayable);
        Assert.Throws<InvalidDataException>(() => catalog.GetCue(FirstCueSource, 0, Token));
        Assert.Throws<InvalidDataException>(() => catalog.Enumerate(Token));
        Assert.NotEmpty(catalog.Render(catalog.GetEffect(0, Token).Id, Token).Rendered.InterleavedPcm16);
    }

    [Fact]
    public void Factory_RejectsCueRawBytesThatDisagreeWithSerializedIdentity()
    {
        var fixture = BuildSources();
        ((byte[])fixture.CueBanks[1].Bank.Records[0].RecordRaw)[8] = 1;
        Assert.Throws<InvalidDataException>(() => fixture.Open(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Enumerate_RateOutsideWavPolicyIsVisibleButCannotRender()
    {
        var fixture = BuildSources();
        fixture = fixture with
        {
            Identity = fixture.Identity with
            {
                RuntimeProfile = fixture.Identity.RuntimeProfile with
                {
                    MixerProfile = fixture.Identity.RuntimeProfile.MixerProfile with { AiFrequencyReturnHz = 1_000_000 }
                }
            }
        };
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        var entry = catalog.GetEffect(0, Token);
        Assert.Equal(N64RomAudioEntryStatus.OutputLimit, entry.Status);
        Assert.False(entry.IsPlayable);
        Assert.False(string.IsNullOrWhiteSpace(entry.UnavailableReason));
        Assert.Throws<InvalidDataException>(() => catalog.Render(entry.Id, Token));
    }

    [Theory]
    [InlineData("common.sfx.n64")]
    [InlineData("sfx/common.sfx.n64")]
    [InlineData("SFX/A/COMMON.SFX.N64")]
    [InlineData("sfx\\a\\common.sfx.n64")]
    [InlineData("sfx/a/../a/common.sfx.n64")]
    [InlineData("other/sfx/a/common.sfx.n64")]
    public void GetCue_RequiresExactFullCarvedPath(string wrongSource)
    {
        var catalog = BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => catalog.GetCue(wrongSource, 0, Token));
        var valid = catalog.GetCue(FirstCueSource, 0, Token);
        Assert.Throws<InvalidDataException>(() => catalog.Render(valid.Id with { CueSource = wrongSource }, Token));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void GetEntry_RejectsOutOfRangeIndices(int index)
    {
        var catalog = BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => catalog.GetEffect(index, Token));
        Assert.Throws<InvalidDataException>(() => catalog.GetCue(FirstCueSource, index, Token));
    }

    [Fact]
    public void Render_RejectsForeignOrMalformedEntryIdentity()
    {
        var catalog = BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        var effect = catalog.GetEffect(0, Token);
        var cue = catalog.GetCue(FirstCueSource, 0, Token);
        N64RomAudioEntryId[] invalid =
        [
            effect.Id with { RomSha256 = new string('B', 64) },
            effect.Id with { Kind = (N64RomAudioEntryKind)99 },
            effect.Id with { Index = 5 },
            effect.Id with { CueSource = FirstCueSource },
            cue.Id with { CueSource = null },
            cue.Id with { Index = 4 }
        ];
        foreach (var id in invalid)
        {
            Assert.Throws<InvalidDataException>(() => catalog.Render(id, Token));
        }
    }

    [Fact]
    public void Open_RejectsInvalidRomFramingRatherThanTrustingAFileName()
    {
        Assert.Throws<InvalidDataException>(() => N64RomAudioCatalog.Open([], Token));
        Assert.Throws<InvalidDataException>(() =>
            N64RomAudioCatalog.Open([0x80, 0x37, 0x12, 0x40], Token));
        Assert.Throws<InvalidDataException>(() =>
            N64RomAudioCatalog.Open([0x37, 0x80, 0x40, 0x12], Token));
        using var scratch = new N64CatalogScratchDirectory();
        var path = Path.Combine(scratch.Path, "not-a-rom.z64");
        File.WriteAllBytes(path, [0x50, 0x54, 0x52, 0]);
        Assert.Throws<InvalidDataException>(() => N64RomAudioCatalog.Open(path, Token));
    }

    [Fact]
    public void Cancellation_IsObservedBeforeInputValidationAndAfterEnumerationCacheExists()
    {
        var fixture = BuildSources();
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        var entries = catalog.Enumerate(Token);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64RomAudioCatalog.Open("missing-cancelled.z64", cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64RomAudioCatalog.Open([], cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => fixture.Open(cancellationToken: cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => catalog.Enumerate(cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => catalog.GetEffect(0, cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => catalog.GetCue(FirstCueSource, 0, cancelled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => catalog.Render(entries[0].Id, cancelled.Token));
        Assert.Equal(entries.Select(entry => entry.Id), catalog.Enumerate(Token).Select(entry => entry.Id));
    }

    internal static SyntheticSources BuildSources()
    {
        var (pointer, wave) = N64SoundToolsBankTests.BuildPair(0, 0);
        // Keep the unsupported continuation opaque while making the combined
        // five-component region even: four 17-byte events plus this 18-byte
        // event put the u16 local-wave table at offset 150, not 149.
        byte[] unsupported = [.. BuildEvent(0, 0x30)[..^1], 0xE2, 0x00];
        var fx = N64SoundToolsFxBankTests.BuildFxData(
            [BuildEvent(0, 0x30), BuildEvent(1, 0x30), BuildEvent(0, 0x60), BuildEvent(0, 0x7F), unsupported],
            [0, 1, 2]);
        var runtime = new N64SoundToolsRuntimeProfile(new string('A', 64), 0x45, 0,
            new string('C', 64), 4, 0x160,
            new N64SoundToolsMixerProfile("synthetic test mixer", "NTSC", 48_681_812, 22_050, 2208, 2207, 22_047));
        var identity = new N64RomAudioIdentity(new string('A', 64), 1024, runtime,
            "audio/bank.ptr.n64", "audio/waves.wbk", "audio/effects.bfx");
        N64SfxCueBankSource[] cueBanks =
        [
            new(SecondCueSource, BuildCueBank(0)),
            new(FirstCueSource, BuildCueBank(0, 1, 2, 3))
        ];
        return new SyntheticSources(identity, pointer, wave, fx, cueBanks, BuildMap());
    }

    private static byte[] BuildEvent(byte localWave, byte note)
    {
        return
        [
            0x81, localWave, 0x84, 1, 0x7F, 1, 0x7F, 1, 0x7F, 0x10,
            0x9C, 0x7F, 0xA6, 0x7F, note, 32, 0x80
        ];
    }

    private static N64SfxCueBank BuildCueBank(params uint[] aliases)
    {
        var bytes = new byte[aliases.Length * N64SfxCueBank.RecordSize + N64SfxCueBank.TerminatorSize];
        for (var index = 0; index < aliases.Length; index++)
        {
            var offset = index * N64SfxCueBank.RecordSize;
            bytes[offset + 3] = 0x3C;
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset + 4), 0x1000);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset + 6), 0x1000);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset + 8), aliases[index]);
        }

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(bytes.Length - 4), uint.MaxValue);
        return N64SfxCueBank.Parse(bytes);
    }

    private static N64CompiledSfxAliasMap BuildMap()
    {
        return new N64CompiledSfxAliasMap(
            "synthetic build", new string('A', 64), 0, 4, new string('B', 64), 4, new string('C', 64),
            2, 5, sizeof(ushort), ushort.MaxValue, ushort.MaxValue,
            N64CompiledSfxAliasMapResolver.EffectIndexMask,
            N64CompiledSfxAliasMapResolver.DefaultPackedHighBitsMask, 0, null, [], null,
            new Dictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>(),
            new Dictionary<uint, N64CompiledSfxDynamicAliasRule>
            {
                [2] = new(2, "synthetic live selector",
                [
                    new N64CompiledSfxDynamicAliasCase("selector == 0", 0),
                    new N64CompiledSfxDynamicAliasCase("otherwise", ushort.MaxValue)
                ])
            },
            new Dictionary<uint, N64CompiledSfxDynamicTargetRule>(), [0, ushort.MaxValue, 0]);
    }

    internal sealed record SyntheticSources(
        N64RomAudioIdentity Identity,
        byte[] PointerData,
        byte[] WaveData,
        byte[] FxData,
        N64SfxCueBankSource[] CueBanks,
        N64CompiledSfxAliasMap Map)
    {
        internal N64RomAudioCatalog Open(bool withMap = true, CancellationToken cancellationToken = default)
        {
            return N64RomAudioCatalog.CreateForValidatedSources(Identity, PointerData, WaveData, FxData, CueBanks,
                withMap ? Map : null, cancellationToken);
        }
    }
}

internal sealed class N64CatalogScratchDirectory : IDisposable
{
    private readonly string _outputRoot;

    internal N64CatalogScratchDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                || !Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
            {
                continue;
            }

            _outputRoot = System.IO.Path.Combine(directory.FullName, "TestOutput");
            Path = System.IO.Path.Combine(_outputRoot, "n64-catalog-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            return;
        }

        throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
    }

    internal string Path { get; }

    public void Dispose()
    {
        var target = System.IO.Path.GetFullPath(Path);
        Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }
    }
}