using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class N64SfxCueReferencePlaybackResolverTests
{
    private const string CueSource = "sfx/level.sfx.n64";

    [Fact]
    public void Resolve_FixedTargetPreservesExactCueAndReferenceMetadata()
    {
        var bank = BuildBank(0xABCD_0000);
        var map = BuildMap();

        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            bank,
            0,
            map);

        Assert.Equal(CueSource, result.CueSource);
        Assert.Equal(bank.SerializedSha256, result.CueBankSha256);
        Assert.Same(bank.Records[0], result.Cue);
        Assert.Equal(0xFE, result.Cue.LoopFlagRaw);
        Assert.Equal(0x12, result.Cue.ProgramRaw);
        Assert.Equal(0x34, result.Cue.CategoryRaw);
        Assert.Equal(0x56, result.Cue.NoteRaw);
        Assert.Equal(0x789A, result.Cue.FalloffRaw);
        Assert.Equal(0xBCDE, result.Cue.VolumeRaw);
        Assert.Equal(0xABCD_0000u, result.Cue.AliasRaw);

        Assert.Equal(0xABCD_0000u, result.AliasResolution.Alias);
        Assert.Equal(0u, result.AliasResolution.LookupAlias);
        Assert.Equal(N64CompiledSfxAliasMapResolver.ResolvedStatus,
            result.AliasResolution.Status);
        Assert.Equal(0x8403u, result.AliasResolution.CompiledTargetRaw);
        Assert.Equal(3, result.AliasResolution.EffectIndex);
        Assert.Equal(0x8400u, result.AliasResolution.RoutingFlagsRaw);
        Assert.Equal(N64CompiledSfxAliasMapResolver.CompiledTableBasis,
            result.AliasResolution.ResolutionBasis);
        Assert.Null(result.AliasResolution.DynamicRule);

        Assert.Equal(N64SfxCueReferencePlaybackResolver.ResolutionBasis, result.Basis);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.Fidelity, result.Fidelity);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.AppliedCueFields,
            result.AppliedCueFields);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.UnappliedCueFields,
            result.UnappliedCueFields);
        Assert.Null(result.EffectScaleOverride);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.CueVolumeNotAppliedBasis,
            result.CueVolumeApplicationBasis);
        Assert.True(result.IsRenderable);
        Assert.Equal(3, result.RequireEffectIndex());
    }

    [Fact]
    public void Resolve_ZeroVolumeOutsideExactSpiderManTupleRemainsUnapplied()
    {
        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            BuildBankWithVolume(0, 0),
            0,
            BuildMap());

        Assert.True(result.IsRenderable);
        Assert.Null(result.EffectScaleOverride);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.AppliedCueFields,
            result.AppliedCueFields);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.UnappliedCueFields,
            result.UnappliedCueFields);
        Assert.Equal(N64SfxCueReferencePlaybackResolver.CueVolumeNotAppliedBasis,
            result.CueVolumeApplicationBasis);
    }

    [Fact]
    public void RequireEffectIndex_ExplicitNoPlayFailsClosedWithCueIdentity()
    {
        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            BuildBank(1),
            0,
            BuildMap());

        Assert.False(result.IsRenderable);
        var exception = Assert.Throws<InvalidDataException>(() =>
            result.RequireEffectIndex());
        Assert.Equal(
            "cue sfx/level.sfx.n64 record 0 alias 0x00000001 is an " +
            "executable-pinned explicit no-play target",
            exception.Message);
    }

    [Fact]
    public void RequireEffectIndex_LiveStateTargetFailsClosedWithCueIdentity()
    {
        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            BuildBank(2),
            0,
            BuildMap());

        Assert.False(result.IsRenderable);
        Assert.Equal(N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
            result.AliasResolution.Status);
        Assert.NotNull(result.AliasResolution.DynamicRule);
        var exception = Assert.Throws<InvalidDataException>(() =>
            result.RequireEffectIndex());
        Assert.Equal(
            "cue sfx/level.sfx.n64 record 0 alias 0x00000002 depends on live " +
            "executable state and has no single reference-render target",
            exception.Message);
    }

    [Fact]
    public void RequireEffectIndex_CompiledTargetStateBranchFailsClosed()
    {
        const uint rawTarget = 0x8003;
        var targetRule = new N64CompiledSfxDynamicTargetRule(
            rawTarget,
            "u32@(manager + 0x1DC)",
            [
                new N64CompiledSfxDynamicAliasCase("state == 0", 3),
                new N64CompiledSfxDynamicAliasCase("state != 0", 1)
            ]);
        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            BuildBank(0),
            0,
            BuildMap(
                firstTargetRaw: rawTarget,
                routingFlagsMask: 0x7C00,
                stateDependentTargetFlagsMask: 0x8000,
                dynamicTargetRules: new Dictionary<uint, N64CompiledSfxDynamicTargetRule>
                {
                    [rawTarget] = targetRule
                }));

        Assert.False(result.IsRenderable);
        Assert.Equal(N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
            result.AliasResolution.Status);
        Assert.Equal(rawTarget, result.AliasResolution.CompiledTargetRaw);
        Assert.Null(result.AliasResolution.EffectIndex);
        Assert.Equal(0u, result.AliasResolution.RoutingFlagsRaw);
        Assert.Equal(N64CompiledSfxAliasMapResolver.ExecutableTargetStateBranchBasis,
            result.AliasResolution.ResolutionBasis);
        Assert.Collection(result.AliasResolution.DynamicRule!.Cases,
            item => Assert.Equal(3u, item.CompiledTargetRaw),
            item => Assert.Equal(1u, item.CompiledTargetRaw));
        var exception = Assert.Throws<InvalidDataException>(() =>
            result.RequireEffectIndex());
        Assert.Contains("depends on live executable state", exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RequireEffectIndex_OutsideTableFailsClosedWithCueIdentity()
    {
        var result = N64SfxCueReferencePlaybackResolver.Resolve(
            CueSource,
            BuildBank(3),
            0,
            BuildMap());

        Assert.False(result.IsRenderable);
        Assert.Equal(N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus,
            result.AliasResolution.Status);
        var exception = Assert.Throws<InvalidDataException>(() =>
            result.RequireEffectIndex());
        Assert.Equal(
            "cue sfx/level.sfx.n64 record 0 alias 0x00000003 is outside the " +
            "executable-pinned alias table",
            exception.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Resolve_RejectsCueIndexOutsideExactBank(int cueIndex)
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            N64SfxCueReferencePlaybackResolver.Resolve(
                CueSource,
                BuildBank(0),
                cueIndex,
                BuildMap()));

        Assert.Equal(
            $"cue record index {cueIndex} is outside 0..0 for {CueSource}",
            exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Resolve_RejectsEmptyOrWhitespaceCueSource(string cueSource)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            N64SfxCueReferencePlaybackResolver.Resolve(
                cueSource,
                BuildBank(0),
                0,
                BuildMap()));

        Assert.Equal("cueSource", exception.ParamName);
    }

    [Fact]
    public void Resolve_RejectsNullSourceBankAndMap()
    {
        var bank = BuildBank(0);
        var map = BuildMap();

        var sourceException = Assert.Throws<ArgumentNullException>(() =>
            N64SfxCueReferencePlaybackResolver.Resolve(null!, bank, 0, map));
        Assert.Equal("cueSource", sourceException.ParamName);

        var bankException = Assert.Throws<ArgumentNullException>(() =>
            N64SfxCueReferencePlaybackResolver.Resolve(CueSource, null!, 0, map));
        Assert.Equal("cueBank", bankException.ParamName);

        var mapException = Assert.Throws<ArgumentNullException>(() =>
            N64SfxCueReferencePlaybackResolver.Resolve(CueSource, bank, 0, null!));
        Assert.Equal("compiledAliasMap", mapException.ParamName);
    }

    private static N64SfxCueBank BuildBank(params uint[] aliases) =>
        BuildBankWithVolume(0xBCDE, aliases);

    private static N64SfxCueBank BuildBankWithVolume(
        ushort volumeRaw,
        params uint[] aliases)
    {
        var data = new byte[aliases.Length * N64SfxCueBank.RecordSize +
                            N64SfxCueBank.TerminatorSize];
        for (var index = 0; index < aliases.Length; index++)
        {
            var offset = index * N64SfxCueBank.RecordSize;
            data[offset] = 0xFE;
            data[offset + 1] = 0x12;
            data[offset + 2] = 0x34;
            data[offset + 3] = 0x56;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 4), 0x789A);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 6), volumeRaw);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset + 8), aliases[index]);
        }

        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(data.Length - N64SfxCueBank.TerminatorSize),
            N64SfxCueBank.TerminatorValue);
        return N64SfxCueBank.Parse(data);
    }

    private static N64CompiledSfxAliasMap BuildMap(
        uint firstTargetRaw = 0x8403,
        uint routingFlagsMask = N64CompiledSfxAliasMapResolver.DefaultPackedHighBitsMask,
        uint stateDependentTargetFlagsMask = 0,
        IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>? dynamicTargetRules = null)
    {
        var dynamicRule = new N64CompiledSfxDynamicAliasRule(
            2,
            "synthetic live selector",
            [
                new N64CompiledSfxDynamicAliasCase("selector == 0", 0x8403),
                new N64CompiledSfxDynamicAliasCase("otherwise", ushort.MaxValue)
            ]);

        return new N64CompiledSfxAliasMap(
            "synthetic build",
            new string('A', 64),
            0,
            4,
            new string('B', 64),
            4,
            new string('C', 64),
            2,
            4,
            sizeof(ushort),
            ushort.MaxValue,
            ushort.MaxValue,
            N64CompiledSfxAliasMapResolver.EffectIndexMask,
            routingFlagsMask,
            stateDependentTargetFlagsMask,
            null,
            [],
            null,
            new Dictionary<
                N64CompiledSfxCueContextKey,
                N64CompiledSfxCueContextResolution>(),
            new Dictionary<uint, N64CompiledSfxDynamicAliasRule>
            {
                [2] = dynamicRule
            },
            dynamicTargetRules ??
                new Dictionary<uint, N64CompiledSfxDynamicTargetRule>(),
            [firstTargetRaw, ushort.MaxValue, 0]);
    }
}
