// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh;

/// <summary>
///     Lays the picture of a mirroring surface, such as chrome, on it for a file that has no camera. The games find the place in
///     the picture from the surface's normal and the camera; here someone looks level at it from between +X and +Z.
/// </summary>
internal static class StillReflection
{
    // Seen from a corner, the walls along both axes show different parts of the picture.
    private static readonly Vector3 Right = Vector3.Normalize(new Vector3(1, 0, -1));

    /// <summary>The place in the picture, from its top left.</summary>
    /// <param name="normal">The normal of the surface.</param>
    /// <param name="scale">How much of the picture half a turn passes, in halves.</param>
    internal static Vector2 At(Vector3 normal, Vector2 scale) =>
        new(.5f + Vector3.Dot(normal, Right) * scale.X, .5f + normal.Y * scale.Y);

    /// <summary>Lays the pictures on the mirroring surfaces of a PS2 level, whose vertices have the normals where others have theirs.</summary>
    internal static Ps2GeomScene Apply(Ps2GeomScene scene) => !scene.Leaves.Exists(static leaf => leaf.Reflection is not null)
        ? scene
        : new Ps2GeomScene
        {
            Leaves = scene.Leaves.ConvertAll(static leaf => leaf.Reflection is { } mirror && mirror.Normals.Length == leaf.Vertices.Length
                ? leaf.WithGeometry(
                    [
                        .. leaf.Vertices.Select((vertex, index) =>
                        {
                            var place = At(mirror.Normals.Span[index], new Vector2(mirror.UScale, mirror.VScale) / 512f);
                            return vertex with { U = place.X, V = place.Y };
                        })
                    ], leaf.SourceBatchStarts)
                : leaf),
            MdlPreamble = scene.MdlPreamble,
            Bones = scene.Bones,
            Inch = scene.Inch
        };
}
