namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     An additional SHA-pinned executable code or data range needed to prove
///     a compiled table's ownership, duplicated call path, or target encoding.
/// </summary>
public sealed record N64CompiledSfxEvidenceRange(
    string Kind,
    string Purpose,
    int Offset,
    int Length,
    string Sha256);
