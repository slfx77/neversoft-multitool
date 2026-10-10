namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Parsed RenderWare 3.x DFF (Clump) file.
///     Contains frame hierarchy, geometries, materials, and atomic links.
///     Used for THPS3 PS2 .SKN files (version 0x0310).
/// </summary>
public sealed class RwDffClump
{
    /// <summary>The first unsupported source declaration for native static preview, or null after supported parsing.</summary>
    /// <remarks>This additive observation never changes compatibility parsing or export; unobserved sources fail closed.</remarks>
    public string? NativePreviewUnsupportedReason { get; init; } =
        "DFF source preview eligibility was not observed by the parser.";

    public required RwFrame[] Frames { get; init; }
    public required RwGeometry[] Geometries { get; init; }
    public required RwAtomic[] Atomics { get; init; }
}
