namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Resolves one exact carved N64 cue record through an executable-pinned
///     alias table. This deliberately selects only the initial BFX effect: it
///     does not infer a positional call site, live selector state, or later
///     handle changes.
/// </summary>
internal static class N64SfxCueReferencePlaybackResolver
{
    public const string ResolutionBasis =
        "exactCueSourceBankShaRecordAliasAndExecutablePinnedBfxTarget";

    public const string Fidelity = "nonPositionalInitialBfxReferenceRender";

    public const string AppliedCueFields = "aliasRaw";

    public const string ExactZeroVolumeAppliedCueFields = "aliasRaw,volumeRaw";

    public const string UnappliedCueFields =
        "loopFlagRaw,programRaw,categoryRaw,noteRaw,falloffRaw,volumeRaw";

    public const string ExactZeroVolumeUnappliedCueFields =
        "loopFlagRaw,programRaw,categoryRaw,noteRaw,falloffRaw";

    public const string CueVolumeNotAppliedBasis =
        "requiresRuntimeCallerVolumeOrPositionBeforeCueQ412Scaling";

    public const string ExactZeroVolumeApplicationBasis =
        "exactSpiderManBootConsumerCueBankRecordAndZeroQ412Annihilation";

    private const string SpiderManBuild = "Spider-Man (USA, final)";
    private const string SpiderManZeroCueSource = "sfx/032.sfx.n64";
    private const string SpiderManZeroCueBankSha256 =
        "919EFA5CD4752D4426189E3DA0B8CB012C8A3AA40F8DC10600BAF851F8F945B9";

    private static readonly ExactZeroVolumeCue[] ExactZeroVolumeCues =
    [
        new(
            49,
            0x0000_019A,
            20,
            0,
            Convert.FromHexString("0002003C100000000000019A00000000")),
        new(
            50,
            0x0000_019B,
            19,
            0,
            Convert.FromHexString("0002003C100000000000019B00000000"))
    ];

    private static readonly EvidenceIdentity[] RequiredZeroVolumeEvidence =
    [
        new(0x18FF4, 0x620,
            "B02F14968AF95EA1AA170232C108242E7B137AB58DCDDC1B190BEAF0C682A286"),
        new(0x19980, 0x3F8,
            "838B7B4EFC5D0764A16C55DB847F06DA5AD97C088EE8A662CB0B168EA5C495B1"),
        new(0x19A6C, 0x2C,
            "7D9B808F8C79298C3C4F3E73BC8CE88C6D446327B0D6597DE9CC7D7B3F43B149"),
        new(0x19E40, 0x41C,
            "2AFFB083F8E062A56BB6E8534D375F8094D4EEE22D057A5902B7B8C6D90E2CCB"),
        new(0x19F38, 0x38,
            "CF42C6D875962913AE99609C8649643394244C497E601F3B04BA68EBC154FF0E"),
        new(0x1A37C, 0x2C,
            "186241D0277C5CF1BBDDCBF02795707186FA8B828C354AFB6554AEAE6362E478"),
        new(
            N64CompiledSfxAliasMapResolver.SpiderManQueuedEffectStartOffset,
            N64CompiledSfxAliasMapResolver.SpiderManQueuedEffectStartLength,
            N64CompiledSfxAliasMapResolver.SpiderManQueuedEffectStartSha256),
        new(
            N64CompiledSfxAliasMapResolver.SpiderManHandleVolumeSetterOffset,
            N64CompiledSfxAliasMapResolver.SpiderManHandleVolumeSetterLength,
            N64CompiledSfxAliasMapResolver.SpiderManHandleVolumeSetterSha256)
    ];

    public static N64SfxCueReferencePlayback Resolve(
        string cueSource,
        N64SfxCueBank cueBank,
        int cueIndex,
        N64CompiledSfxAliasMap compiledAliasMap)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cueSource);
        ArgumentNullException.ThrowIfNull(cueBank);
        ArgumentNullException.ThrowIfNull(compiledAliasMap);

        if ((uint)cueIndex >= (uint)cueBank.Records.Count)
        {
            throw new InvalidDataException(
                $"cue record index {cueIndex} is outside 0..{cueBank.Records.Count - 1} " +
                $"for {cueSource}");
        }

        var cue = cueBank.Records[cueIndex];
        var aliasResolution = compiledAliasMap.Resolve(
            cue.AliasRaw,
            cueSource,
            cueBank.SerializedSha256);
        var exactZeroVolume = IsExactZeroVolumeCue(
            cueSource,
            cueBank.SerializedSha256,
            cue,
            aliasResolution,
            compiledAliasMap);
        return new N64SfxCueReferencePlayback(
            cueSource,
            cueBank.SerializedSha256,
            cue,
            aliasResolution,
            ResolutionBasis,
            Fidelity,
            exactZeroVolume ? ExactZeroVolumeAppliedCueFields : AppliedCueFields,
            exactZeroVolume ? ExactZeroVolumeUnappliedCueFields : UnappliedCueFields,
            exactZeroVolume ? (byte)0 : null,
            exactZeroVolume ? ExactZeroVolumeApplicationBasis : CueVolumeNotAppliedBasis);
    }

    private static bool IsExactZeroVolumeCue(
        string cueSource,
        string cueBankSha256,
        N64SfxCueRecord cue,
        N64CompiledSfxAliasResolution aliasResolution,
        N64CompiledSfxAliasMap map)
    {
        // Every pinned Spider-Man consumer performs the unsigned operation
        // ((callerOrFalloffVolume * volumeRaw) >> 12) * 3 >> 2 before the
        // route queues its u8 Sound Tools handle volume. A nonzero cue still
        // needs that missing caller/position input, but zero annihilates it
        // before either truncating shift and is therefore context-independent.
        if (!HasExactSpiderManVolumeConsumer(map) ||
            !string.Equals(cueSource, SpiderManZeroCueSource, StringComparison.Ordinal) ||
            !string.Equals(
                cueBankSha256,
                SpiderManZeroCueBankSha256,
                StringComparison.Ordinal))
        {
            return false;
        }

        var profile = ExactZeroVolumeCues.FirstOrDefault(item => item.Index == cue.Index);
        return profile != null &&
               cue.VolumeRaw == 0 &&
               cue.AliasRaw == profile.AliasRaw &&
               cue.RecordRaw.SequenceEqual(profile.RecordRaw) &&
               aliasResolution.Status == N64CompiledSfxAliasMapResolver.ResolvedStatus &&
               aliasResolution.EffectIndex == profile.EffectIndex &&
               aliasResolution.RoutingFlagsRaw == profile.RoutingFlagsRaw;
    }

    private static bool HasExactSpiderManVolumeConsumer(N64CompiledSfxAliasMap map)
    {
        if (!string.Equals(map.Build, SpiderManBuild, StringComparison.Ordinal) ||
            !string.Equals(
                map.BootSha256,
                N64SoundToolsRuntimeProfileResolver.SpiderManBootSha256,
                StringComparison.Ordinal) ||
            map.LookupRoutineOffset !=
                N64CompiledSfxAliasMapResolver.SpiderManLookupRoutineOffset ||
            map.LookupRoutineLength !=
                N64CompiledSfxAliasMapResolver.SpiderManLookupRoutineLength ||
            !string.Equals(
                map.LookupRoutineSha256,
                N64CompiledSfxAliasMapResolver.SpiderManLookupRoutineSha256,
                StringComparison.Ordinal) ||
            map.TableOffset != N64CompiledSfxAliasMapResolver.SpiderManTableOffset ||
            !string.Equals(
                map.TableSha256,
                N64CompiledSfxAliasMapResolver.SpiderManTableSha256,
                StringComparison.Ordinal) ||
            map.MaximumAliasInclusive !=
                N64CompiledSfxAliasMapResolver.SpiderManMaximumAliasInclusive ||
            map.EffectCount != N64CompiledSfxAliasMapResolver.SpiderManEffectCount ||
            map.TableEntrySize != sizeof(uint) ||
            map.CueAliasMask != uint.MaxValue ||
            map.ExplicitNoTargetRaw !=
                N64CompiledSfxAliasMapResolver.SpiderManExplicitNoTargetRaw ||
            map.EffectIndexMask !=
                N64CompiledSfxAliasMapResolver.SpiderManEffectIndexMask ||
            map.RoutingFlagsMask !=
                N64CompiledSfxAliasMapResolver.SpiderManRoutingFlagsMask ||
            map.StateDependentTargetFlagsMask != 0)
        {
            return false;
        }

        return RequiredZeroVolumeEvidence.All(expected =>
            map.PinnedEvidenceRanges.Any(actual =>
                actual.Kind == N64CompiledSfxAliasMapResolver.CodeEvidenceKind &&
                actual.Offset == expected.Offset &&
                actual.Length == expected.Length &&
                string.Equals(actual.Sha256, expected.Sha256, StringComparison.Ordinal)));
    }

    private sealed record ExactZeroVolumeCue(
        int Index,
        uint AliasRaw,
        int EffectIndex,
        uint RoutingFlagsRaw,
        byte[] RecordRaw);

    private sealed record EvidenceIdentity(int Offset, int Length, string Sha256);
}

/// <summary>
///     One exact cue-to-compiled-target resolution. <see cref="RequireEffectIndex"/>
///     fails closed unless the executable-pinned outcome is a single static
///     BFX effect.
/// </summary>
internal sealed record N64SfxCueReferencePlayback(
    string CueSource,
    string CueBankSha256,
    N64SfxCueRecord Cue,
    N64CompiledSfxAliasResolution AliasResolution,
    string Basis,
    string Fidelity,
    string AppliedCueFields,
    string UnappliedCueFields,
    byte? EffectScaleOverride,
    string CueVolumeApplicationBasis)
{
    public bool IsRenderable =>
        AliasResolution.Status == N64CompiledSfxAliasMapResolver.ResolvedStatus &&
        AliasResolution.EffectIndex.HasValue;

    public int RequireEffectIndex()
    {
        if (IsRenderable)
            return AliasResolution.EffectIndex!.Value;

        var identity =
            $"cue {CueSource} record {Cue.Index} alias 0x{Cue.AliasRaw:X8}";
        return AliasResolution.Status switch
        {
            N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus =>
                throw new InvalidDataException(
                    $"{identity} is an executable-pinned explicit no-play target"),
            N64CompiledSfxAliasMapResolver.DynamicOverrideStatus =>
                throw new InvalidDataException(
                    $"{identity} depends on live executable state and has no single " +
                    "reference-render target"),
            N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus =>
                throw new InvalidDataException(
                    $"{identity} is outside the executable-pinned alias table"),
            _ => throw new InvalidDataException(
                $"{identity} has unsupported compiled resolution status " +
                $"{AliasResolution.Status}")
        };
    }
}
