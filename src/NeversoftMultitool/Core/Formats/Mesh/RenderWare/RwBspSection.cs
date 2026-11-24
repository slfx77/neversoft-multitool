using System.Numerics;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     A leaf sector (AtomicSection) in the BSP tree, containing mesh geometry data.
///     Each section has its own vertex/triangle data and references materials from the World's shared list.
/// </summary>
public sealed class RwBspSection
{
    /// <summary>Original inclusive world-space box when both endpoints are finite and ordered.</summary>
    internal Bounds3? AuthoredBounds { get; init; }
    /// <summary>Complete sector AF01 version-six fields following the per-triangle collision flags.</summary>
    internal RwBspSectorRenderInfo? RenderInfo { get; init; }
    /// <summary>The sector's material-effects extension leaves the normal hardware pipeline selected.</summary>
    internal bool UsesDefaultMaterialPipeline { get; init; }
    public required int MatListWindowBase { get; init; }
    public required Vector3[] Vertices { get; init; }
    public required Vector3[]? Normals { get; init; }
    /// <summary>Original four vertex-normal lanes, before the compatibility viewer normalizes XYZ.</summary>
    internal RenderWarePackedNormal[]? PackedNormals { get; init; }
    public required RwVertexColor[]? Colors { get; init; }
    /// <summary>First texture-coordinate set, in source vertex order.</summary>
    public required Vector2[]? UVs { get; init; }
    /// <summary>Second source set when the world declares TEXTURED2.</summary>
    public Vector2[]? SecondaryUVs { get; init; }
    public required RwTriangle[] Triangles { get; init; }
    /// <summary>Ordered draw batches and original list/strip indices from one complete BinMesh declaration.</summary>
    public RwBinMesh? SourceBinMesh { get; init; }

    /// <summary>
    ///     Neversoft's raw per-triangle collision flags, in exactly the same
    ///     order as <see cref="Triangles" />. THPS3 stores these after the
    ///     atomic-sector STRUCT in its <c>0x0294AF01</c> extension payload:
    ///     version 6 followed by one little-endian <c>u16</c> per triangle.
    ///     An empty array means that the optional extension was absent,
    ///     malformed, ambiguous, or a different version; ordinary render
    ///     geometry remains usable in that case, while a dedicated collision
    ///     view can fail closed.
    /// </summary>
    public ushort[] TriangleCollisionFlags { get; init; } = [];
}
