using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Geometry containing vertices, normals, UVs, triangles, and materials.
/// </summary>
public sealed class RwGeometry
{
    /// <summary>Gets complete standalone AF02 metadata without applying incoming-part replacement requests.</summary>
    internal RwNeversoftGeometryData? NeversoftGeometry { get; init; }

    /// <summary>The declared source morph-target count, or null when no parser provenance is available.</summary>
    /// <remarks>Existing geometry preparation still retains target zero only. Native static preview requires exactly one.</remarks>
    public int? SourceMorphTargetCount { get; init; }

    /// <summary>Gets a complete original BinMesh declaration, retaining batch order and strip-degenerate indices.</summary>
    /// <remarks>Malformed, duplicate or unsupported declarations separately retain the clump's native-preview refusal.</remarks>
    public RwBinMesh? SourceBinMesh { get; init; }

    public required int Flags { get; init; }
    public required Vector3[] Vertices { get; init; }
    public required Vector3[]? Normals { get; init; }
    public required Vector2[]? UVs { get; init; }
    public required RwVertexColor[]? Colors { get; init; }
    public required RwTriangle[] Triangles { get; init; }
    public required RwMaterial[] Materials { get; init; }
    public required Vector4 BoundingSphere { get; init; }
}
