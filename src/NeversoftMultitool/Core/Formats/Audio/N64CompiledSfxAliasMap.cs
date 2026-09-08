using System.Collections.Frozen;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     A build-pinned game-level alias-to-BFX table recovered from executable
///     code. This is intentionally separate from the cross-platform raw cue
///     fields: only the cue alias participates in this proven N64 join.
/// </summary>
public sealed record N64CompiledSfxAliasMap(
    string Build,
    string BootSha256,
    int LookupRoutineOffset,
    int LookupRoutineLength,
    string LookupRoutineSha256,
    int TableOffset,
    string TableSha256,
    int MaximumAliasInclusive,
    int EffectCount,
    int TableEntrySize,
    uint CueAliasMask,
    uint ExplicitNoTargetRaw,
    uint EffectIndexMask,
    uint RoutingFlagsMask,
    uint StateDependentTargetFlagsMask,
    IReadOnlySet<uint>? AllowedRoutingFlagsRaw,
    IReadOnlyList<N64CompiledSfxEvidenceRange> PinnedEvidenceRanges,
    N64CompiledSfxCueOwnerLayout? CueOwnerLayout,
    IReadOnlyDictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>
        ContextualResolutions,
    IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule> DynamicOverrideRules,
    IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule> DynamicTargetRules,
    IReadOnlyList<uint> StaticTableRaw)
{
    public IReadOnlySet<uint> DynamicOverrideAliases { get; } =
        DynamicOverrideRules.Keys.ToFrozenSet();

    public N64CompiledSfxAliasResolution Resolve(
        uint alias,
        string? cueSource = null,
        string? cueBankSha256 = null)
    {
        var lookupAlias = alias & CueAliasMask;
        if (lookupAlias > (uint)MaximumAliasInclusive)
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus,
                null,
                null,
                null,
                N64CompiledSfxAliasMapResolver.OutsidePinnedTableBasis,
                null);
        }

        if (cueSource != null && cueBankSha256 != null &&
            ContextualResolutions.TryGetValue(
                new N64CompiledSfxCueContextKey(cueSource, cueBankSha256, lookupAlias),
                out var contextual))
        {
            if (contextual.CompiledTargetRaw is { } contextualTarget)
            {
                return ResolveTarget(
                    alias,
                    lookupAlias,
                    contextualTarget,
                    contextual.ResolutionBasis);
            }

            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                null,
                null,
                null,
                contextual.ResolutionBasis,
                contextual.StateDependentRule);
        }

        if (DynamicOverrideRules.TryGetValue(lookupAlias, out var dynamicRule))
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                null,
                null,
                null,
                N64CompiledSfxAliasMapResolver.ExecutableStateBranchBasis,
                dynamicRule);
        }

        var raw = StaticTableRaw[(int)lookupAlias];
        return ResolveTarget(
            alias,
            lookupAlias,
            raw,
            N64CompiledSfxAliasMapResolver.CompiledTableBasis);
    }

    private N64CompiledSfxAliasResolution ResolveTarget(
        uint alias,
        uint lookupAlias,
        uint raw,
        string resolutionBasis)
    {
        if (raw == ExplicitNoTargetRaw)
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus,
                raw,
                null,
                null,
                resolutionBasis,
                null);
        }

        if ((raw & StateDependentTargetFlagsMask) != 0)
        {
            if (!DynamicTargetRules.TryGetValue(raw, out var targetRule))
            {
                throw new InvalidDataException(
                    $"compiled target 0x{raw:X8} sets a state-dependent flag but has no " +
                    "executable-pinned state rule");
            }

            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                raw,
                null,
                raw & RoutingFlagsMask,
                N64CompiledSfxAliasMapResolver.ExecutableTargetStateBranchBasis,
                new N64CompiledSfxDynamicAliasRule(
                    lookupAlias,
                    targetRule.SelectorBasis,
                    targetRule.Cases));
        }

        return new N64CompiledSfxAliasResolution(
            alias,
            lookupAlias,
            N64CompiledSfxAliasMapResolver.ResolvedStatus,
            raw,
            checked((int)(raw & EffectIndexMask)),
            raw & RoutingFlagsMask,
            resolutionBasis,
            null);
    }

    public int? DecodeEffectIndex(uint compiledTargetRaw)
    {
        return compiledTargetRaw == ExplicitNoTargetRaw ||
               (compiledTargetRaw & StateDependentTargetFlagsMask) != 0
            ? null
            : checked((int)(compiledTargetRaw & EffectIndexMask));
    }

    public uint? DecodeRoutingFlags(uint compiledTargetRaw)
    {
        return compiledTargetRaw == ExplicitNoTargetRaw ||
               (compiledTargetRaw & StateDependentTargetFlagsMask) != 0
            ? null
            : compiledTargetRaw & RoutingFlagsMask;
    }
}
