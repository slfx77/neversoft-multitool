// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The vector latched by NORMAL, in local packed and transformed bind-space form.</summary>
internal readonly record struct NdsAuthoredNormal(int Packed, Vector3 BindDirection, int MatrixOwner)
{
    internal Vector3 DocumentNormal(bool useLocalPosition)
    {
        var normal = useLocalPosition
            ? new Vector3(Signed10(Packed), Signed10(Packed >> 10), Signed10(Packed >> 20))
            : BindDirection;
        if (Packed < 0 || normal.LengthSquared() == 0) return Vector3.UnitY;
        return Vector3.Normalize(new Vector3(normal.X, normal.Z, -normal.Y));
    }

    private static int Signed10(int word) => (word << 22) >> 22;
}
