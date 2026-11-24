using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

internal static class RwSkinBindMatrix
{
    internal static bool IsUsable(Matrix4x4 matrix) =>
        FiniteAffine(matrix) && Matrix4x4.Invert(matrix, out var inverse) && Finite(inverse);

    internal static bool FiniteAffine(Matrix4x4 value) => Finite(value) &&
        value.M14.Equals(0f) && value.M24.Equals(0f) && value.M34.Equals(0f) && value.M44.Equals(1f);

    internal static bool Finite(Matrix4x4 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) && float.IsFinite(value.M13) && float.IsFinite(value.M14) &&
        float.IsFinite(value.M21) && float.IsFinite(value.M22) && float.IsFinite(value.M23) && float.IsFinite(value.M24) &&
        float.IsFinite(value.M31) && float.IsFinite(value.M32) && float.IsFinite(value.M33) && float.IsFinite(value.M34) &&
        float.IsFinite(value.M41) && float.IsFinite(value.M42) && float.IsFinite(value.M43) && float.IsFinite(value.M44);
}
