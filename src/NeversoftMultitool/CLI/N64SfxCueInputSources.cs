using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

internal sealed record N64SfxCueInputSources(
    string InputSource,
    string SelectionBasis,
    IReadOnlyList<N64SfxCueBankSource> Banks,
    N64CompiledSfxAliasMap? CompiledAliasMap,
    N64SfxCueEffectBankBindingProvenance? EffectBankBinding);
