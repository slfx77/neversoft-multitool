// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds Scorpion's tail as his code lays out its run-time model.</summary>
/// <remarks>
///     <para>
///         The model (final scorpion.bin 0x8012650C) has 23 rings of four vertices, vertex (r, s) at 4r + s, and 88
///         faces with flags 0x0887: textured, drawn, Gouraud and lit, single-sided. Face (r, s) for r = 0 to 21 joins
///         vertices [4r + s, 4(r + 1) + s, 4r + (s + 1) % 4, 4(r + 1) + (s + 1) % 4]; its corner (r, s) has the texel
///         (u0 + s du, v0 + (r &amp; 3) dv) of texture 0x35A7A03D with du = (u3 - u0) &gt;&gt; 2 and dv = (v3 - v0) / 4,
///         its s + 1 and r + 1 corners one du and one dv further, so u goes around the tail and v along it, repeating
///         every four ring gaps. Every colour index is 0 into a table of 0x808080.
///     </para>
///     <para>
///         Every frame (0x80126FD4) ring 0 is the four side points on the body, part 1, and ring 22 the four on the hook,
///         part 16, each with the normal from its ring's centre; those rings are bound to their parts. Rings 1 to 21 sit
///         on their joints (<see cref="PsxSplineAppendageFrames" />) at radius 16 - (rsin((r + 1) 42) &gt;&gt; 9) world
///         units, read from the executable's sine table, with each side's direction as its normal. The model is lit by
///         the face path from those normals, so the faces take the figure's own lit material treatment.
///     </para>
///     <para>
///         The texture entry's corners are taken as the image's corner texels; the loader's placement of an entry inside
///         its image was not read.
///     </para>
/// </remarks>
internal static class PsxScorpionTailBuilder
{
    /// <summary>The tail texture, set by checksum (scorpion.psx texture 18, the hook's image).</summary>
    internal const uint TextureHash = 0x35A7A03Du;

    /// <summary>The radius of rings 1 to 21 in world units, from the executable's sine table at 0x800ACC38.</summary>
    private static readonly int[] RingRadii = [15, 15, 14, 14, 13, 13, 13, 12, 12, 11, 11, 11, 10, 10, 10, 9, 9, 9, 9, 9, 9];

    /// <summary>The radius of one inner ring in world units.</summary>
    /// <param name="ring">The ring, 1 to 21.</param>
    /// <returns>The radius.</returns>
    internal static int RingRadiusWorldUnits(int ring) => RingRadii[ring - 1];

    /// <summary>Appends the tail.</summary>
    /// <param name="rig">The planned joints.</param>
    /// <param name="rest">The rest frame of every added joint.</param>
    /// <param name="restWorlds">The rest world transform of each of the file's own bones.</param>
    /// <param name="texture">The tail texture's size in texels.</param>
    /// <param name="vertices">Receives the corners.</param>
    /// <param name="indices">Receives the triangles.</param>
    /// <param name="influences">Receives each corner's joint.</param>
    internal static void Append(PsxSplineAppendageRig rig, IReadOnlyList<PsxSplineAppendageFrames.Frame> rest,
        IReadOnlyList<Matrix4x4> restWorlds, (int Width, int Height) texture, List<ModelVertex> vertices,
        List<int> indices, List<ModelBoneInfluences> influences)
    {
        var rings = PsxSplineAppendageRig.TailRings;
        var corners = new (Vector3 Position, Vector3 Normal, int Bone)[rings, 4];
        PartRing(corners, 0, restWorlds[PsxSplineAppendageRig.BodyPart], rig.BodyPoint, PsxSplineAppendageRig.BodyPart);
        PartRing(corners, rings - 1, restWorlds[PsxSplineAppendageRig.HookPart], rig.HookPoint,
            PsxSplineAppendageRig.HookPart);
        for (var ring = 1; ring < rings - 1; ring++)
        {
            var bone = rig.RingBone(ring);
            var frame = rest[bone - rig.FirstBone];
            var radius = RingRadiusWorldUnits(ring) * rig.WorldUnit;
            for (var side = 0; side < 4; side++)
            {
                var direction = SideDirection(side);
                corners[ring, side] = (frame.Place(direction * radius), frame.Turn(direction), bone);
            }
        }

        var du = (texture.Width - 1) >> 2;
        var dv = (texture.Height - 1) / 4;
        for (var ring = 0; ring < rings - 1; ring++)
        {
            for (var side = 0; side < 4; side++)
            {
                var next = (side + 1) % 4;
                var u = side * du;
                var v = (ring & 3) * dv;
                PsxOckRibbonBuilder.AddQuad(vertices, indices, influences,
                    Corner(corners[ring, side], u, v, texture),
                    Corner(corners[ring + 1, side], u, v + dv, texture),
                    Corner(corners[ring, next], u + du, v, texture),
                    Corner(corners[ring + 1, next], u + du, v + dv, texture));
            }
        }
    }

    /// <summary>A ring on a part: its four side points, each with the normal from the ring's centre.</summary>
    private static void PartRing((Vector3 Position, Vector3 Normal, int Bone)[,] corners, int ring, Matrix4x4 world,
        Func<int, Vector3> point, int bone)
    {
        var centre = point(0);
        for (var side = 0; side < 4; side++)
        {
            var local = point(side + 1);
            corners[ring, side] = (Vector3.Transform(local, world),
                Vector3.Normalize(Vector3.TransformNormal(local - centre, world)), bone);
        }
    }

    /// <summary>Side s of an inner ring at angle s times 90 degrees: U, X, -U and -X, the joint's +X, +Y, -X and -Y.</summary>
    private static Vector3 SideDirection(int side) => side switch
    {
        0 => Vector3.UnitX,
        1 => Vector3.UnitY,
        2 => -Vector3.UnitX,
        _ => -Vector3.UnitY
    };

    private static (ModelVertex Corner, int Joint) Corner((Vector3 Position, Vector3 Normal, int Bone) corner, int u,
        int v, (int Width, int Height) texture)
    {
        return (PsxOckRibbonBuilder.NeutralCorner(corner.Position, corner.Normal,
            PsxOckRibbonBuilder.TexelUv(u, v, texture)), corner.Bone);
    }
}
