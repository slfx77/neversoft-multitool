namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     A state branch narrowed only when the exact boot, carved source path,
///     bank bytes, alias, and runtime-owner lifetime all match independently
///     audited ownership evidence. The audited production maps currently leave
///     this collection empty and therefore require live state before narrowing.
/// </summary>
public sealed record N64CompiledSfxCueContextResolution(
    string Source,
    string BankSha256,
    uint Alias,
    string ResolutionBasis,
    uint OwnerLevelIndex,
    ushort OwnerSelector,
    uint? ActiveStateAddress,
    string OwnerStateBasis,
    uint? CompiledTargetRaw,
    N64CompiledSfxDynamicAliasRule? StateDependentRule);
