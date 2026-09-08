namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     A second-stage executable branch selected by a flag in an already
///     resolved compiled target. The table target is not a fixed BFX index
///     until the named live state is known.
/// </summary>
public sealed record N64CompiledSfxDynamicTargetRule(
    uint CompiledTargetRaw,
    string SelectorBasis,
    IReadOnlyList<N64CompiledSfxDynamicAliasCase> Cases);
