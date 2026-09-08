namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The selected bank for one SFX cue sheet. A null bank means the sheet is
///     unpaired or ambiguous. Alias matches are high-confidence cross-stem
///     matches; exact-stem and unowned results both leave <see cref="IsAlias" /> false.
/// </summary>
internal readonly record struct SfxCueOwnership(
    int CueIndex,
    int? BankIndex,
    bool IsAlias = false);
