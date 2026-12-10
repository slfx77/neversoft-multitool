// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The rule by which the PS1 block path places a sprite corner, and the checks of what the rule's clip-space form
///     assumes about a camera and a node.
/// </summary>
/// <remarks>
///     <para>
///         In a view space with X right, Y up and -Z forward, write u = x/(-z) and v = y/(-z) for a position, and
///         du, dv for the mate's u, v less the anchor's. The corner is then
///         anchor + w*(c*dv, -s*du, 0)/sqrt((s*du)^2 + dv^2), at the anchor's depth, where w is the corner's signed
///         half-width and c and s come from the game's executable
///         (<see cref="Psx.PsxSpriteExpansion.CornerScale" /> and <see cref="Psx.PsxSpriteExpansion.AspectScale" />).
///         A vertical axis gives a corner c*w to the side; a horizontal axis gives one w above or below.
///     </para>
///     <para>
///         <see cref="ExpandInClip" /> is the same rule from a world-to-clip matrix, and is the arithmetic of the
///         PSX_SPRITE_CORNER vertex stage of the packet shader, line for line. It reads the horizontal and vertical
///         projection scales as the lengths of the matrix's first two columns. That is right when the three world
///         directions the matrix maps to clip X, clip Y and clip W are mutually perpendicular, which is what a
///         symmetric perspective lens behind a rigid view gives; <see cref="IsSymmetricRigidPerspective" /> checks it.
///         It scales the half-width by the length of the node world matrix's first row, which is right when the node
///         scales uniformly; <see cref="TryReadUniformScale" /> checks that.
///     </para>
///     <para>
///         <see cref="ExpandInClip" /> takes the screen difference multiplied by the clip W of both ends. While both
///         ends are in front of the camera that is a positive multiple of du and dv, so the corner is the same. When
///         exactly one end is behind the camera plane, the divided difference would turn every corner to the other
///         side of the axis and the board would face away; the product keeps each corner on the side the visible
///         part of the axis gives. What the game draws in that state is not established.
///     </para>
///     <para>
///         When the anchor and mate project to one point the rule divides by zero. The game's divide is unguarded
///         there; under the R3000's documented result its corners land within a few pixels of the anchor. Both forms
///         here leave the corner on the anchor.
///     </para>
/// </remarks>
internal static class PsxSpriteCornerProjection
{
    /// <summary>How far from perpendicular, as a cosine, two of the camera's clip directions may be.</summary>
    private const float PerpendicularTolerance = 1e-4f;

    /// <summary>How far, as a fraction, the lengths of a node's axes may differ.</summary>
    private const float UniformScaleTolerance = 1e-4f;

    /// <summary>Places one corner in view space.</summary>
    /// <param name="anchor">The anchor in view space (X right, Y up, -Z forward).</param>
    /// <param name="mate">The mate in the same space.</param>
    /// <param name="halfWidth">The corner's signed half-width in view-space units.</param>
    /// <param name="cornerScale">c of the rule.</param>
    /// <param name="aspectScale">s of the rule.</param>
    /// <returns>The corner, at the anchor's depth; the anchor itself when the axis has no length on screen.</returns>
    internal static Vector3 ExpandInView(Vector3 anchor, Vector3 mate, float halfWidth, float cornerScale,
        float aspectScale)
    {
        var du = mate.X / -mate.Z - anchor.X / -anchor.Z;
        var dv = mate.Y / -mate.Z - anchor.Y / -anchor.Z;
        var n = MathF.Sqrt(aspectScale * du * aspectScale * du + dv * dv);
        if (!(n > 0f))
        {
            return anchor;
        }

        return anchor + halfWidth * new Vector3(cornerScale * dv / n, -aspectScale * du / n, 0f);
    }

    /// <summary>Places one corner in clip space, as the packet shader's sprite vertex stage does.</summary>
    /// <param name="anchor">The anchor in the node's space.</param>
    /// <param name="mate">The mate in the node's space.</param>
    /// <param name="halfWidth">The corner's signed half-width in the node's units.</param>
    /// <param name="world">The node's row-vector world matrix.</param>
    /// <param name="viewProjection">The row-vector world-to-clip matrix.</param>
    /// <param name="cornerScale">c of the rule.</param>
    /// <param name="aspectScale">s of the rule.</param>
    /// <returns>The corner's clip position; its Z and W are the anchor's.</returns>
    internal static Vector4 ExpandInClip(Vector3 anchor, Vector3 mate, float halfWidth, Matrix4x4 world,
        Matrix4x4 viewProjection, float cornerScale, float aspectScale) =>
        ExpandWithSurfacePosition(anchor, mate, halfWidth, world, viewProjection, cornerScale, aspectScale, out _);

    /// <summary>Also returns the expanded world position used by the inspection fill.</summary>
    internal static Vector4 ExpandWithSurfacePosition(Vector3 anchor, Vector3 mate, float halfWidth, Matrix4x4 world,
        Matrix4x4 viewProjection, float cornerScale, float aspectScale, out Vector3 surfacePosition)
    {
        var anchorWorld = Vector4.Transform(new Vector4(anchor, 1f), world);
        var mateWorld = Vector4.Transform(new Vector4(mate, 1f), world);
        var sigma = new Vector3(world.M11, world.M12, world.M13).Length();
        var anchorClip = Vector4.Transform(anchorWorld, viewProjection);
        var mateClip = Vector4.Transform(mateWorld, viewProjection);
        var right = new Vector3(viewProjection.M11, viewProjection.M21, viewProjection.M31);
        var up = new Vector3(viewProjection.M12, viewProjection.M22, viewProjection.M32);
        var p00 = right.Length();
        var p11 = up.Length();
        var du = (mateClip.X * anchorClip.W - anchorClip.X * mateClip.W) / p00;
        var dv = (mateClip.Y * anchorClip.W - anchorClip.Y * mateClip.W) / p11;
        var n = MathF.Sqrt(aspectScale * du * aspectScale * du + dv * dv);
        var across = n > 0f
            ? sigma * halfWidth * new Vector2(cornerScale * dv, -aspectScale * du) / n
            : Vector2.Zero;
        surfacePosition = new Vector3(anchorWorld.X, anchorWorld.Y, anchorWorld.Z) +
            across.X * right / p00 + across.Y * up / p11;
        return anchorClip + new Vector4(p00 * across.X, p11 * across.Y, 0f, 0f);
    }

    /// <summary>Checks that a world-to-clip matrix is a symmetric perspective lens behind a rigid, unmirrored view.</summary>
    /// <param name="viewProjection">The row-vector world-to-clip matrix.</param>
    /// <returns>
    ///     True when the world directions mapped to clip X, clip Y and clip W are finite, not zero, mutually
    ///     perpendicular and right-handed with clip W pointing forward. An orthographic lens fails (no direction maps
    ///     to clip W), as do a lens shifted off its axis, a sheared view and a mirrored one.
    /// </returns>
    internal static bool IsSymmetricRigidPerspective(Matrix4x4 viewProjection)
    {
        var right = new Vector3(viewProjection.M11, viewProjection.M21, viewProjection.M31);
        var up = new Vector3(viewProjection.M12, viewProjection.M22, viewProjection.M32);
        var forward = new Vector3(viewProjection.M14, viewProjection.M24, viewProjection.M34);
        var rightLength = right.Length();
        var upLength = up.Length();
        var forwardLength = forward.Length();
        if (!float.IsFinite(rightLength) || !float.IsFinite(upLength) || !float.IsFinite(forwardLength) ||
            !(rightLength > 0f) || !(upLength > 0f) || !(forwardLength > 0f))
        {
            return false;
        }

        return MathF.Abs(Vector3.Dot(right, forward)) <= PerpendicularTolerance * rightLength * forwardLength &&
               MathF.Abs(Vector3.Dot(up, forward)) <= PerpendicularTolerance * upLength * forwardLength &&
               MathF.Abs(Vector3.Dot(right, up)) <= PerpendicularTolerance * rightLength * upLength &&
               Vector3.Dot(Vector3.Cross(right, up), forward) < 0f;
    }

    /// <summary>Reads the one scale of a node whose world matrix turns, moves and scales uniformly.</summary>
    /// <param name="world">The node's row-vector world matrix.</param>
    /// <param name="scale">The length every axis has, when they agree.</param>
    /// <returns>
    ///     True when the matrix is affine and its three axes are finite, not zero, of one length and mutually
    ///     perpendicular.
    /// </returns>
    internal static bool TryReadUniformScale(Matrix4x4 world, out float scale)
    {
        var x = new Vector3(world.M11, world.M12, world.M13);
        var y = new Vector3(world.M21, world.M22, world.M23);
        var z = new Vector3(world.M31, world.M32, world.M33);
        scale = x.Length();
        var yLength = y.Length();
        var zLength = z.Length();
        if (world.M14 != 0f || world.M24 != 0f || world.M34 != 0f || world.M44 != 1f ||
            !float.IsFinite(scale) || !float.IsFinite(yLength) || !float.IsFinite(zLength) || !(scale > 0f))
        {
            return false;
        }

        var tolerance = UniformScaleTolerance * scale;
        return MathF.Abs(yLength - scale) <= tolerance && MathF.Abs(zLength - scale) <= tolerance &&
               MathF.Abs(Vector3.Dot(x, y)) <= tolerance * scale && MathF.Abs(Vector3.Dot(y, z)) <= tolerance * scale &&
               MathF.Abs(Vector3.Dot(x, z)) <= tolerance * scale;
    }
}
