namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64CompiledSfxAliasResolution(
    uint Alias,
    uint LookupAlias,
    string Status,
    uint? CompiledTargetRaw,
    int? EffectIndex,
    uint? RoutingFlagsRaw,
    string ResolutionBasis,
    N64CompiledSfxDynamicAliasRule? DynamicRule);
