using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Binds decoded vertices to skeleton bones by matrix provenance. The DS has no
///     per-vertex weights — a vertex belongs entirely to the matrix that transformed
///     it — so every influence is a single joint at weight 1.
/// </summary>
public sealed class NdsSkinAssignment
{
    public required int SkeletonIndex { get; init; }
    public required IReadOnlyDictionary<int, int> BoneByProvenance { get; init; }

    /// <summary>Use original joint-local coordinates with identity inverse binds.</summary>
    public bool UseLocalPositions { get; init; }

    /// <summary>
    ///     Source triangles drawable at bind or any accepted source frame. A
    ///     collapsed bind can hide geometry that expands later in the clip.
    /// </summary>
    internal IReadOnlyDictionary<NdsGeometryGroup, bool[]>? DrawableTrianglesByGroup { get; init; }

    public ModelBoneInfluences InfluenceOf(in NdsVertex vertex)
    {
        return ModelBoneInfluences.Single(
            BoneByProvenance.TryGetValue(vertex.Matrix, out var bone) ? bone : 0);
    }
}
