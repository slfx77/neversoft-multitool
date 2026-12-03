// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Decodes GX matrix operands in source row-vector order.</summary>
internal static class NdsGxMatrixEncoding
{
    internal static float Fixed(uint value) => (int)value / 4096f;

    internal static Matrix4x4 Read4X4(ReadOnlySpan<uint> p)
    {
        return new Matrix4x4(
            Fixed(p[0]), Fixed(p[1]), Fixed(p[2]), Fixed(p[3]),
            Fixed(p[4]), Fixed(p[5]), Fixed(p[6]), Fixed(p[7]),
            Fixed(p[8]), Fixed(p[9]), Fixed(p[10]), Fixed(p[11]),
            Fixed(p[12]), Fixed(p[13]), Fixed(p[14]), Fixed(p[15]));
    }

    internal static Matrix4x4 Read4X3(ReadOnlySpan<uint> p)
    {
        return new Matrix4x4(
            Fixed(p[0]), Fixed(p[1]), Fixed(p[2]), 0f,
            Fixed(p[3]), Fixed(p[4]), Fixed(p[5]), 0f,
            Fixed(p[6]), Fixed(p[7]), Fixed(p[8]), 0f,
            Fixed(p[9]), Fixed(p[10]), Fixed(p[11]), 1f);
    }

    internal static Matrix4x4 Read3X3(ReadOnlySpan<uint> p)
    {
        return new Matrix4x4(
            Fixed(p[0]), Fixed(p[1]), Fixed(p[2]), 0f,
            Fixed(p[3]), Fixed(p[4]), Fixed(p[5]), 0f,
            Fixed(p[6]), Fixed(p[7]), Fixed(p[8]), 0f,
            0f, 0f, 0f, 1f);
    }

    // GX mode 1 transforms and latches TEXCOORD when issued. In signed 12.4 register
    // units the input vector is (s, t, 1, 1); only the first two output columns contribute.
    internal static Vector2 ReadTextureCoordinate(uint packed, uint imageParameters, Matrix4x4 matrix)
    {
        var s = (short)(packed & 0xffff);
        var t = (short)(packed >> 16);
        if ((imageParameters >> 30) != 1)
        {
            return new Vector2(s, t) / 16f;
        }

        return new Vector2(Project(s, t, matrix.M11, matrix.M21, matrix.M31, matrix.M41),
            Project(s, t, matrix.M12, matrix.M22, matrix.M32, matrix.M42)) / 16f;

        static short Project(short s, short t, float sWeight, float tWeight, float zWeight, float wWeight)
        {
            // Discard the fractional register bits before narrowing to the signed output.
            var value = (double)s * sWeight + (double)t * tWeight + zWeight + wWeight;
            return unchecked((short)(long)Math.Floor(value));
        }
    }
}
