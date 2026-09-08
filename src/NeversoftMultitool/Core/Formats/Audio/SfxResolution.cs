namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The classified result of resolving an SFX cue table against one explicit
///     KAT or VAB companion bank.
/// </summary>
public sealed record SfxResolution(
    SfxResolutionKind Kind,
    IReadOnlyList<SfxExtractor.SfxSampleInfo> Samples);
