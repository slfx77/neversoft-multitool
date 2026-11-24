namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Parsed RenderWare 3.x DFF (Clump) file.
///     Contains frame hierarchy, geometries, materials, and atomic links.
///     Used for THPS3 PS2 .SKN files (version 0x0310).
/// </summary>
public sealed class RwDffClump
{
    /// <summary>Gets the original clump library identifier, or null when no file parser observed it.</summary>
    public uint? SourceLibraryId { get; init; }

    /// <summary>Gets original fresh-load catalog identity and inactive frame-channel binding, without activating a controller.</summary>
    internal RwFreshPs2ClumpMetadata? FreshPs2Metadata { get; init; }

    /// <summary>The actor's joint hierarchy, retained when costume atomics are attached ahead of the base.</summary>
    internal RwSkinData? BaseHierarchySkin { get; init; }

    /// <summary>True for a composed outfit atomic whose AF02 mask removed its entire BinMesh draw stream.</summary>
    internal bool IsMaskedOut(RwGeometry geometry) => BaseHierarchySkin != null && geometry.Triangles.Length == 0 &&
        geometry.SourceBinMesh is { TotalIndexCount: 0, Meshes.Count: 0 };

    /// <summary>The first unsupported source declaration for native static preview, or null after supported parsing.</summary>
    /// <remarks>This additive observation never changes compatibility parsing or export; unobserved sources fail closed.</remarks>
    public string? NativePreviewUnsupportedReason { get; init; } =
        "DFF source preview eligibility was not observed by the parser.";

    public required RwFrame[] Frames { get; init; }
    public required RwGeometry[] Geometries { get; init; }
    public required RwAtomic[] Atomics { get; init; }
}
