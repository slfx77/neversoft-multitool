namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     State-dependent branches recovered from one SHA-pinned executable
///     lookup routine. Conditions deliberately name raw MIPS state reads rather
///     than assigning unproved gameplay meanings to them. A null case target is
///     an explicitly retained outcome that the pinned runtime-state evidence
///     does not establish.
/// </summary>
public sealed record N64CompiledSfxDynamicAliasRule(
    uint Alias,
    string SelectorBasis,
    IReadOnlyList<N64CompiledSfxDynamicAliasCase> Cases);
