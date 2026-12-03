using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Joint-major affine samples in the model document's basis, before portable TRS fitting.</summary>
internal sealed record ModelJointMatrixSamples(int SkeletonIndex, float[] Times, Matrix4x4[][] JointSamples,
    bool StaticGxNormals);
