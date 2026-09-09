namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64SfxCueMappingSummary(
    string CueMappingStatus,
    int ResolvedTargetCount,
    int ExplicitlyUnmappedCount,
    int DynamicOverrideCount,
    int StateDependentUnknownCount,
    int OutsidePinnedTableCount)
{
    internal int ExhaustiveStateDependentCount =>
        DynamicOverrideCount - StateDependentUnknownCount;

    internal static N64SfxCueMappingSummary Create(
        IReadOnlyList<N64SfxCueBankSource> banks,
        N64CompiledSfxAliasMap? compiledAliasMap)
    {
        ArgumentNullException.ThrowIfNull(banks);
        if (compiledAliasMap == null)
        {
            return new N64SfxCueMappingSummary("unresolved", 0, 0, 0, 0, 0);
        }

        var resolutions = banks
            .SelectMany(source => source.Bank.Records.Select(record =>
                compiledAliasMap.Resolve(
                    record.AliasRaw,
                    source.Source,
                    source.Bank.SerializedSha256)))
            .ToArray();
        var resolvedTargetCount = resolutions.Count(static resolution =>
            resolution.Status == N64CompiledSfxAliasMapResolver.ResolvedStatus);
        var explicitlyUnmappedCount = resolutions.Count(static resolution =>
            resolution.Status == N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus);
        var dynamicOverrideCount = resolutions.Count(static resolution =>
            resolution.Status == N64CompiledSfxAliasMapResolver.DynamicOverrideStatus);
        var stateDependentUnknownCount = resolutions.Count(static resolution =>
            resolution.DynamicRule?.Cases.Any(static item =>
                item.CompiledTargetRaw == null) == true);
        var outsidePinnedTableCount = resolutions.Count(static resolution =>
            resolution.Status == N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus);
        var cueMappingStatus = (outsidePinnedTableCount, stateDependentUnknownCount, dynamicOverrideCount) switch
        {
            (not 0, _, _) => "partialOutsidePinnedTable",
            (_, not 0, _) => "partialStateDependentOutcomeNotEstablished",
            (_, _, not 0) => "resolvedIncludingStateDependentChoicesAndExplicitNoTarget",
            _ => "resolvedIncludingExplicitNoTarget"
        };

        return new N64SfxCueMappingSummary(
            cueMappingStatus,
            resolvedTargetCount,
            explicitlyUnmappedCount,
            dynamicOverrideCount,
            stateDependentUnknownCount,
            outsidePinnedTableCount);
    }
}
