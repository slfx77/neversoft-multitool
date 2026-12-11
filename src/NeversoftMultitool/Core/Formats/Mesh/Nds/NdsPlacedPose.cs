// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Static constructor pose before gameplay changes an NPC or pickup.</summary>
internal readonly record struct NdsPlacedPose(int X, int Y, int Z, NdsGxDirectionMatrix Basis)
{
    internal static NdsPlacedPose? ResolveSk8land(NdsSk8landPlacement? input, NdsCollisionFile? collision)
    {
        if (input is not { Type: 2 or 4 or 7 or 10 } prop || collision is not { Version: 1 } ||
            prop.Degrees is < -360 or > 360)
            return null;

        // Type 7 probes from thirty units above its height and stands on the hit.
        // Type 10 probes from its authored height and stands on the hit (020B3D0C).
        // Both pickup classes query at their own height, raising the origin only if
        // needed to keep it at least three units above ground (020B3A90, 020B5180).
        long start = (long)prop.Z + (prop.Type == 7 ? 30 * 4096 : 0);
        if (start > int.MaxValue || !collision.TryGetGroundHeight(prop.X, prop.Y, (int)start, out var ground))
            return null;
        long z = prop.Type is 7 or 10 ? ground : Math.Max((long)prop.Z, (long)ground + 3 * 4096);
        if (z > int.MaxValue) return null;

        // 02049660 divides signed degrees into 4096 steps by truncation, then reads
        // the signed Q12 sine/cosine pair at 020DA514.
        return new(prop.X, prop.Y, (int)z, NdsGxDirectionMatrix.FromYaw(prop.Degrees));
    }

    internal static NdsPlacedPose? ResolveDownhillJamBarrel(
        NdsDownhillJamBarrelPlacement? input, NdsCollisionFile? collision)
    {
        if (input is not { } barrel || collision is not { Version: 3 } ||
            !collision.TryGetDownhillJamGroundHeight(barrel.X, barrel.Y, barrel.Z, out int ground))
            return null;

        return new(barrel.X, barrel.Y, ground, NdsGxDirectionMatrix.FromYaw(barrel.Degrees));
    }

    internal Vector3 Offset => new((X >> 3) / 4096f, (Z >> 3) / 4096f, -(Y >> 3) / 4096f);

    // After the writer maps source (x,y,z) to display (x,z,-y), source Z yaw is display Y yaw.
    internal Vector3 Rotate(Vector3 display) =>
        new((display.X * Basis.Xx - display.Z * Basis.Yx) / 4096f, display.Y,
            (-display.X * Basis.Xy + display.Z * Basis.Yy) / 4096f);
}
