// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The original Wii ghost's keyed row-vector basis and relative-axis interpolation.</summary>
internal static class DhjWiiGhostOrientation
{
    private const float SmallAngle = 0.03490658476948738f;
    private const float HalfTurnSkew = 0.01f;

    /// <summary>Constructs the three original basis rows from the stored radians.</summary>
    internal static Matrix4x4 AtKey(Vector3 radians) =>
        Matrix4x4.CreateRotationX(-radians.X) * Matrix4x4.CreateRotationY(radians.Y) *
        Matrix4x4.CreateRotationZ(-radians.Z);

    /// <summary>Interpolates the original basis components, retaining exact endpoints and the retail small-angle branch.</summary>
    internal static Matrix4x4 Interpolate(Matrix4x4 from, Matrix4x4 to, float amount)
    {
        if (amount <= 0)
        {
            return from;
        }
        if (amount >= 1)
        {
            return to;
        }
        if (!float.IsFinite(amount) || !Matrix4x4.Invert(from, out var inverse))
        {
            throw new InvalidDataException("The Wii ghost orientation cannot be interpolated.");
        }

        var relative = inverse * to;
        var skew = new Vector3(relative.M23 - relative.M32, relative.M31 - relative.M13,
            relative.M12 - relative.M21);
        var sine = skew.Length();
        var cosine = relative.M11 + relative.M22 + relative.M33 - 1;
        var angle = MathF.Atan2(sine, cosine);
        if (angle < SmallAngle)
        {
            var right = Normalize(Blend(Row1(from), Row1(to), amount));
            var up = Normalize(Blend(Row2(from), Row2(to), amount));
            var at = Normalize(Blend(Row3(from), Row3(to), amount));
            return new Matrix4x4(
                right.X, right.Y, right.Z, 0,
                up.X, up.Y, up.Z, 0,
                at.X, at.Y, at.Z, 0,
                0, 0, 0, 1);
        }

        // Retail 80012008..8001212C selects a positive major component near a half turn.
        // Tiny skew signs must not change that tie/direction rule as quaternion Slerp can.
        var axis = sine <= HalfTurnSkew && cosine <= 0 ? HalfTurnAxis(relative) : Normalize(skew);
        return from * Matrix4x4.CreateFromAxisAngle(axis, angle * amount);
    }

    private static Vector3 HalfTurnAxis(Matrix4x4 value)
    {
        if (value.M11 > value.M22 && value.M11 > value.M33)
        {
            return Normalize(new Vector3(2 * (1 + value.M11), value.M12 + value.M21, value.M13 + value.M31));
        }
        if (value.M22 >= value.M11 && value.M22 > value.M33)
        {
            return Normalize(new Vector3(value.M21 + value.M12, 2 * (1 + value.M22), value.M23 + value.M32));
        }
        return Normalize(new Vector3(value.M31 + value.M13, value.M32 + value.M23, 2 * (1 + value.M33)));
    }

    private static Vector3 Normalize(Vector3 value)
    {
        var length = value.Length();
        return length > 0 ? value / length : value;
    }

    private static Vector3 Blend(Vector3 from, Vector3 to, float amount) => from + (to - from) * amount;

    private static Vector3 Row1(Matrix4x4 value) => new(value.M11, value.M12, value.M13);
    private static Vector3 Row2(Matrix4x4 value) => new(value.M21, value.M22, value.M23);
    private static Vector3 Row3(Matrix4x4 value) => new(value.M31, value.M32, value.M33);
}
