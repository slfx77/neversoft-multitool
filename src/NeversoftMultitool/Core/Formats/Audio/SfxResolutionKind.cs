namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Describes whether an SFX table resolved to authored cue mappings or
///     whether the resolver conservatively exposed the complete companion bank.
/// </summary>
public enum SfxResolutionKind
{
    ResolvedCues,
    FullBankFallback
}
