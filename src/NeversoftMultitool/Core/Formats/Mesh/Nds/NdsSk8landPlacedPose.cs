// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Static constructor pose before gameplay changes an NPC or pickup.</summary>
internal readonly record struct NdsSk8landPlacedPose(int X, int Y, int Z, NdsGxDirectionMatrix Basis)
{
    internal static NdsSk8landPlacedPose? Resolve(NdsSk8landPlacement? input, NdsCollisionFile? collision)
    {
        if (input is not { Type: 2 or 4 or 7 } prop || collision is not { Version: 1 } ||
            prop.Degrees is < -360 or > 360)
            return null;

        // NPCs probe from thirty units above their own height and stand on the hit.
        // Both pickup classes query at their own height, raising the origin only if
        // needed to keep it at least three units above ground (020B3A90, 020B5180).
        long start = (long)prop.Z + (prop.Type == 7 ? 30 * 4096 : 0);
        if (start > int.MaxValue || !collision.TryGetGroundHeight(prop.X, prop.Y, (int)start, out var ground))
            return null;
        long z = prop.Type == 7 ? ground : Math.Max((long)prop.Z, (long)ground + 3 * 4096);
        if (z > int.MaxValue) return null;

        // 02049660 divides signed degrees into 4096 steps by truncation, then reads
        // the signed Q12 sine/cosine pair at 020DA514.
        var step = (prop.Degrees * 4096 / 360) & 4095;
        var radians = step * (Math.Tau / 4096);
        int sin = (int)Math.Round(4096 * Math.Sin(radians)), cos = (int)Math.Round(4096 * Math.Cos(radians));
        return new(prop.X, prop.Y, (int)z, new(cos, sin, 0, -sin, cos, 0, 0, 0, 4096));
    }

    internal Vector3 Offset => new((X >> 3) / 4096f, (Z >> 3) / 4096f, -(Y >> 3) / 4096f);

    // After the writer maps source (x,y,z) to display (x,z,-y), source Z yaw is display Y yaw.
    internal Vector3 Rotate(Vector3 display) =>
        new((display.X * Basis.Xx - display.Z * Basis.Yx) / 4096f, display.Y,
            (-display.X * Basis.Xy + display.Z * Basis.Yy) / 4096f);
}
