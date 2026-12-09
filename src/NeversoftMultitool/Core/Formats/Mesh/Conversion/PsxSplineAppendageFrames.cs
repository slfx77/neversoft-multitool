// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The frames the game gives the points of a spline appendage at one pose, computed in document space from the
///     controllers' origins and, for Scorpion, his body part.
/// </summary>
/// <remarks>
///     Document space maps the game's axes by (x, -y, -z), a proper rotation, and scales every length alike, so sums,
///     normalisations and cross products keep their sense and the construction runs unchanged on document points.
/// </remarks>
internal static class PsxSplineAppendageFrames
{
    /// <summary>The squared length below which a direction is taken as undefined.</summary>
    private const float DegenerateLengthSquared = 1e-12f;

    /// <summary>
    ///     Computes the frame of every joint of the rig from the evaluated world transforms of the file's own bones.
    /// </summary>
    /// <param name="rig">The planned joints.</param>
    /// <param name="worlds">The world transform of each of the file's own bones, in skeleton space.</param>
    /// <returns>One frame per added joint, in the rig's order.</returns>
    internal static Frame[] Evaluate(PsxSplineAppendageRig rig, IReadOnlyList<Matrix4x4> worlds)
    {
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentNullException.ThrowIfNull(worlds);
        var frames = new Frame[rig.BoneCount];
        if (rig.IsTail)
        {
            EvaluateTail(rig, worlds, frames);
        }
        else
        {
            EvaluateTentacles(rig, worlds, frames);
        }

        return frames;
    }

    /// <summary>The samples of one chain at one pose.</summary>
    /// <param name="blends">The chain's fixed blends.</param>
    /// <param name="chain">The controller chain.</param>
    /// <param name="worlds">The world transform of each of the file's own bones.</param>
    /// <returns>The sample points, in document space.</returns>
    internal static Vector3[] Samples(IReadOnlyList<PsxSplineBezier.Blend> blends, PsxSplineControllerChain chain,
        IReadOnlyList<Matrix4x4> worlds)
    {
        var controllers = chain.ObjectIndices.Select(index => worlds[index].Translation).ToArray();
        return blends.Select(blend => blend.Evaluate(controllers)).ToArray();
    }

    /// <summary>
    ///     Doctor Octopus's ribbon points and claws. The ribbon draw (final 0x8002F828) sets point i's side to
    ///     normalize(d x (Cam - P(i+1))) with d = P(i) - P(i+1), the last point reusing the last segment's; because
    ///     P(i+1) - P(i) is parallel to d, that is normalize(d x (Cam - P(i))), a turn about d through P(i) toward the
    ///     camera. Each point's joint therefore has +Y along its d and +X as its side once it faces the camera; at a
    ///     key its +Z is document +Z taken off the axis (+X where the axis is parallel to Z), so a consumer that does
    ///     not face joints sees a defined front.
    /// </summary>
    private static void EvaluateTentacles(PsxSplineAppendageRig rig, IReadOnlyList<Matrix4x4> worlds, Frame[] frames)
    {
        for (var tentacle = 0; tentacle < PsxSplineAppendageRig.Tentacles; tentacle++)
        {
            var points = Samples(PsxSplineBezier.OckSamples, rig.Chains[tentacle], worlds);
            var axis = Vector3.UnitY;
            for (var point = 0; point < PsxSplineAppendageRig.RibbonPoints; point++)
            {
                var segment = Math.Min(point, PsxSplineAppendageRig.RibbonPoints - 2);
                axis = Direction(points[segment] - points[segment + 1], axis);
                frames[rig.RibbonBone(tentacle, point) - rig.FirstBone] =
                    new Frame(points[point], RibbonRotation(axis));
            }

            // The claw sits on the last sample, the seventh controller's origin, aimed along the last chord.
            frames[rig.ClawBone(tentacle) - rig.FirstBone] =
                new Frame(points[^1], ClawRotation(points[^1] - points[^2]));
        }
    }

    /// <summary>
    ///     Scorpion's inner tail rings (final 0x80126FD4). Ring 0's side-0 direction on his body seeds the frame; each
    ///     ring r from 1 to 21 takes T = normalize(S(r+1) - S(r)), X = normalize(T x U(r-1)) and U = X x T. The joint's
    ///     +X is U, its +Y is X and its +Z is T, so the ring's sides 0 to 3 are its +X, +Y, -X and -Y.
    /// </summary>
    private static void EvaluateTail(PsxSplineAppendageRig rig, IReadOnlyList<Matrix4x4> worlds, Frame[] frames)
    {
        var samples = Samples(PsxSplineBezier.ScorpionSamples, rig.Chains[0], worlds);
        var body = worlds[PsxSplineAppendageRig.BodyPart];
        var centre = Vector3.Transform(rig.BodyPoint(0), body);
        var up = Direction(Vector3.Transform(rig.BodyPoint(1), body) - centre, Vector3.UnitY);
        var forward = Vector3.UnitZ;
        for (var ring = 1; ring < PsxSplineAppendageRig.TailRings - 1; ring++)
        {
            forward = Direction(samples[ring + 1] - samples[ring], forward);
            var cross = Vector3.Cross(forward, up);
            var side = cross.LengthSquared() > DegenerateLengthSquared
                ? Vector3.Normalize(cross)
                : Perpendicular(forward);
            up = Vector3.Cross(side, forward);
            frames[rig.RingBone(ring) - rig.FirstBone] = new Frame(samples[ring], Basis(up, side, forward));
        }
    }

    /// <summary>A ribbon point's frame: +Y along the axis, +Z document +Z taken off it, +X their cross product.</summary>
    /// <param name="axis">The unit axis.</param>
    /// <returns>The rotation from the joint's axes to the document's.</returns>
    private static Quaternion RibbonRotation(Vector3 axis)
    {
        var front = Vector3.UnitZ - axis * axis.Z;
        if (front.LengthSquared() < 1e-8f)
        {
            front = Vector3.UnitX - axis * axis.X;
        }

        front = Vector3.Normalize(front);
        return Basis(Vector3.Cross(axis, front), axis, front);
    }

    /// <summary>
    ///     A claw's frame from the game's angles (0x8005EE54 called from 0x801026F0): from the chord (dx, dy, dz) in
    ///     the game's axes, yaw is -90 or +90 degrees by the sign of dx when dz is zero, 180 degrees less
    ///     atan(dx / -dz) when dz is positive and atan(dx / dz) otherwise; pitch is atan2(dy, h) with
    ///     h = sqrt(dx dx + dz dz), +90 or -90 degrees by the sign of dy when h is zero; roll is zero.
    /// </summary>
    /// <remarks>
    ///     The routine that turns an item's angles into its matrix was not read. Yaw about Y applied after pitch about X,
    ///     M = Ry(yaw) Rx(pitch), is the only order in which these angles point the claw's local -Z along the chord;
    ///     its local X then stays horizontal, as a zero roll leaves it. The angles are taken as exact from the float
    ///     chord: the game's integer deltas and its arctangent table (0x800883F0) are not reproduced. In document space
    ///     the frame is C M C with C = diag(1, -1, -1), which points the claw's document-local +Z along the chord.
    /// </remarks>
    /// <param name="chord">The chord from sample 17 to sample 18, in document space.</param>
    /// <returns>The rotation from the claw's document-local axes to the document's.</returns>
    private static Quaternion ClawRotation(Vector3 chord)
    {
        var game = PsxMeshSemantics.ToGltfPosition(chord);
        double dx = game.X, dy = game.Y, dz = game.Z;
        double yaw;
        if (dz == 0)
        {
            yaw = dx > 0 ? -Math.PI / 2 : Math.PI / 2;
        }
        else
        {
            yaw = dz > 0 ? Math.PI - Math.Atan(dx / -dz) : Math.Atan(dx / dz);
        }

        var h = Math.Sqrt(dx * dx + dz * dz);
        double pitch;
        if (h == 0)
        {
            pitch = dy > 0 ? Math.PI / 2 : -Math.PI / 2;
        }
        else
        {
            pitch = dy > 0 ? Math.Atan(dy / h) : -Math.Atan(-dy / h);
        }
        var (sy, cy) = Math.SinCos(yaw);
        var (sp, cp) = Math.SinCos(pitch);
        return Basis(
            new Vector3((float)cy, 0f, (float)sy),
            new Vector3((float)(-sy * sp), (float)cp, (float)(cy * sp)),
            new Vector3((float)(-sy * cp), (float)(-sp), (float)(cy * cp)));
    }

    /// <summary>The rotation whose local X, Y and Z map to the given orthonormal, right-handed directions.</summary>
    private static Quaternion Basis(Vector3 x, Vector3 y, Vector3 z)
    {
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f)));
    }

    /// <summary>The unit direction of a vector, or the fallback where the vector has none.</summary>
    private static Vector3 Direction(Vector3 vector, Vector3 fallback)
    {
        return vector.LengthSquared() > DegenerateLengthSquared ? Vector3.Normalize(vector) : fallback;
    }

    /// <summary>A unit direction perpendicular to a unit vector.</summary>
    private static Vector3 Perpendicular(Vector3 vector)
    {
        var reference = MathF.Abs(vector.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        return Vector3.Normalize(Vector3.Cross(vector, reference));
    }

    /// <summary>A joint's position and rotation in document space.</summary>
    /// <param name="Position">The joint's origin.</param>
    /// <param name="Rotation">The rotation from the joint's own axes to the document's.</param>
    internal readonly record struct Frame(Vector3 Position, Quaternion Rotation)
    {
        /// <summary>Places a joint-local point.</summary>
        /// <param name="local">The point in the joint's axes.</param>
        /// <returns>The point in document space.</returns>
        internal Vector3 Place(Vector3 local) => Position + Vector3.Transform(local, Rotation);

        /// <summary>Turns a joint-local direction.</summary>
        /// <param name="local">The direction in the joint's axes.</param>
        /// <returns>The direction in document space.</returns>
        internal Vector3 Turn(Vector3 local) => Vector3.Transform(local, Rotation);
    }
}
