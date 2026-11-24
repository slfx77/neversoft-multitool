namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Parsed RenderWare 3.x World (BSP) file.
///     Contains shared materials and a list of atomic (leaf) sectors with geometry data.
///     Used for THPS3 PS2 level BSP files (version 0x0310).
/// </summary>
public sealed class RwBspWorld
{
    public required int FormatFlags { get; init; }
    public required int TotalTriangles { get; init; }
    public required int TotalVertices { get; init; }
    internal int DeclaredSectorCount { get; init; }
    internal bool HasIndependentMaterialTable { get; init; }
    /// <summary>Original static WORLD callbacks for one admitted right-linked THPS3 sector chain.</summary>
    internal RwBspStaticVisibility? StaticVisibility { get; init; }
    public required RwMaterial[] Materials { get; init; }
    public required RwBspSection[] Sections { get; init; }
}
