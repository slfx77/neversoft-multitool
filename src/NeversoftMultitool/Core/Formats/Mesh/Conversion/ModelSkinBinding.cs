using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class ModelSkinBinding
{
    public required int SkeletonIndex { get; init; }
    public required ModelBoneInfluences[] Influences { get; init; }

    /// <summary>Geometry-specific inverse bind matrices in skeleton joint order. Null uses the skeleton's bind.</summary>
    public Matrix4x4[]? InverseBindMatrices { get; init; }
}
