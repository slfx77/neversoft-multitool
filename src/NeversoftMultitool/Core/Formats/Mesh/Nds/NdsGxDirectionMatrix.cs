// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The affine direction basis in the GX's signed 20.12 matrix registers.</summary>
internal readonly record struct NdsGxDirectionMatrix(
    int Xx, int Xy, int Xz, int Yx, int Yy, int Yz, int Zx, int Zy, int Zz)
{
    internal static readonly NdsGxDirectionMatrix Identity = new(4096, 0, 0, 0, 4096, 0, 0, 0, 4096);

    internal static NdsGxDirectionMatrix FromYaw(int degrees)
    {
        var step = (int)((long)degrees * 4096 / 360) & 4095;
        var radians = step * (Math.Tau / 4096);
        var sin = (int)Math.Round(4096 * Math.Sin(radians));
        var cos = (int)Math.Round(4096 * Math.Cos(radians));
        return new(cos, sin, 0, -sin, cos, 0, 0, 0, 4096);
    }

    internal static NdsGxDirectionMatrix? Read(ReadOnlySpan<uint> words, bool fourColumns)
    {
        // Projection terms would couple the fourth component to the normal basis on a
        // later multiply. Placed models use only affine matrices.
        if (fourColumns && (words[3] != 0 || words[7] != 0 || words[11] != 0 || words[15] != 4096))
            return null;
        int row = fourColumns ? 4 : 3;
        return new((int)words[0], (int)words[1], (int)words[2],
            (int)words[row], (int)words[row + 1], (int)words[row + 2],
            (int)words[row * 2], (int)words[row * 2 + 1], (int)words[row * 2 + 2]);
    }

    internal NdsGxDirectionMatrix Multiply(NdsGxDirectionMatrix parent)
    {
        var x = parent.Transform(Xx, Xy, Xz);
        var y = parent.Transform(Yx, Yy, Yz);
        var z = parent.Transform(Zx, Zy, Zz);
        return new(x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z);
    }

    internal (int X, int Y, int Z) Transform(int x, int y, int z) =>
        ((int)(((long)x * Xx + (long)y * Yx + (long)z * Zx) >> 12),
         (int)(((long)x * Xy + (long)y * Yy + (long)z * Zy) >> 12),
         (int)(((long)x * Xz + (long)y * Yz + (long)z * Zz) >> 12));
}
