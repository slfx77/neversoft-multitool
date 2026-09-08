namespace NeversoftMultitool.Core.Formats.Cas;

/// <summary>
///     Inspection-only representation of a CAS polygon-removal sidecar. The records are preserved
///     as metadata; applying them to companion geometry requires platform-specific runtime bindings.
/// </summary>
public sealed class CasPolyRemovalDocument
{
    public required CasPolyRemovalPlatform Platform { get; init; }
    public required uint Version { get; init; }
    public required uint RemovalMask { get; init; }
    public required int SerializedSize { get; init; }
    public required string SerializedSha256 { get; init; }
    public required CasPolyRemovalEntry[] Entries { get; init; }
}
