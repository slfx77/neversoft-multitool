using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Validates portable TRS without approximating authored affine shear.</summary>
internal static class ModelTransformDecomposition
{
    // Relative to the largest coefficient in the linear 3x3 block. Translation
    // must not dilute the check; no absolute floor admits errors on tiny models.
    private const double RelativeLinearTolerance = 1e-6;

    internal static bool TryDecomposeFiniteAffine(
        Matrix4x4 transform,
        out Vector3 scale,
        out Quaternion rotation,
        out Vector3 translation)
    {
        scale = default;
        rotation = default;
        translation = default;
        if (!IsFinite(transform)
            || !transform.M14.Equals(0f) || !transform.M24.Equals(0f)
            || !transform.M34.Equals(0f) || !transform.M44.Equals(1f)
            || !Matrix4x4.Decompose(transform, out scale, out rotation, out translation))
        {
            return false;
        }

        var rotationLengthSquared = rotation.LengthSquared();
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z)
            || !float.IsFinite(translation.X) || !float.IsFinite(translation.Y) || !float.IsFinite(translation.Z)
            || !float.IsFinite(rotationLengthSquared) || rotationLengthSquared <= 0f)
        {
            return false;
        }

        rotation = Quaternion.Normalize(rotation);
        var recomposed = Matrix4x4.CreateScale(scale)
                         * Matrix4x4.CreateFromQuaternion(rotation)
                         * Matrix4x4.CreateTranslation(translation);
        if (!IsFinite(recomposed) || translation != transform.Translation)
        {
            return false;
        }

        ReadOnlySpan<float> source =
        [
            transform.M11, transform.M12, transform.M13,
            transform.M21, transform.M22, transform.M23,
            transform.M31, transform.M32, transform.M33
        ];
        ReadOnlySpan<float> rebuilt =
        [
            recomposed.M11, recomposed.M12, recomposed.M13,
            recomposed.M21, recomposed.M22, recomposed.M23,
            recomposed.M31, recomposed.M32, recomposed.M33
        ];
        double largestCoefficient = 0;
        double largestError = 0;
        for (var i = 0; i < source.Length; i++)
        {
            largestCoefficient = Math.Max(largestCoefficient, Math.Abs((double)source[i]));
            largestError = Math.Max(largestError, Math.Abs((double)source[i] - rebuilt[i]));
        }

        return largestError <= RelativeLinearTolerance * largestCoefficient;
    }

    private static bool IsFinite(Matrix4x4 value)
    {
        ReadOnlySpan<float> coefficients =
        [
            value.M11, value.M12, value.M13, value.M14,
            value.M21, value.M22, value.M23, value.M24,
            value.M31, value.M32, value.M33, value.M34,
            value.M41, value.M42, value.M43, value.M44
        ];
        foreach (var coefficient in coefficients)
        {
            if (!float.IsFinite(coefficient))
            {
                return false;
            }
        }

        return true;
    }
}
