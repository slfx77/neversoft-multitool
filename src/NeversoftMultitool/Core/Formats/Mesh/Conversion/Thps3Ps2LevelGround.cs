// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the objects of a THPS3 level where their scripts have them before they first wait (<see cref="Thps3Ps2NodeScript" />):
///     on the ground, facing the next node, and drawn as far above where they stand as their ground offset says. The ground is the
///     highest surface straight under the object, between the distances above and below it, among the sectors that are there.
/// </summary>
internal sealed class Thps3Ps2LevelGround
{
    private readonly List<(Vector3 A, Vector3 B, Vector3 C)> _triangles = [];

    private Thps3Ps2LevelGround(RwBspWorld world, IReadOnlySet<int> absent)
    {
        for (var index = 0; index < world.Sections.Length; index++)
        {
            if (absent.Contains(index))
            {
                continue;
            }

            var section = world.Sections[index];
            var count = (uint)section.Vertices.Length;
            foreach (var triangle in section.Triangles)
            {
                if ((uint)triangle.V0 < count && (uint)triangle.V1 < count && (uint)triangle.V2 < count)
                {
                    _triangles.Add((section.Vertices[triangle.V0], section.Vertices[triangle.V1], section.Vertices[triangle.V2]));
                }
            }
        }
    }

    /// <summary>Moves the models, people and animals of a level as their scripts do first.</summary>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="level">The level's own script.</param>
    /// <param name="scripts">The global scripts the game loads.</param>
    /// <param name="world">The level's scene, in inches.</param>
    /// <param name="absent">The sectors that are not there, by their index.</param>
    /// <param name="token">Cancels the work.</param>
    internal static void Settle(LevelNodes nodes, Thps3ProQb level, IReadOnlyList<Thps3ProQb> scripts, RwBspWorld world,
        IReadOnlySet<int> absent, CancellationToken token)
    {
        var set = new QbScriptSet([level, .. scripts]);
        Thps3Ps2LevelGround? ground = null;
        nodes.Move((script, next, place) =>
        {
            token.ThrowIfCancellationRequested();
            if (script is not { } name)
            {
                return (place, null, true);
            }

            var start = Thps3Ps2NodeScript.Read(set, name);
            var position = place.Translation;
            foreach (var (above, below) in start.Snaps)
            {
                if ((ground ??= new Thps3Ps2LevelGround(world, absent)).Find(position, above, below) is { } height)
                {
                    position.Y = height;
                }
            }

            // The object's own Z axis points along its path.
            if (start.FacesNext && next is { } to && new Vector2(to.X - position.X, to.Z - position.Z) is var way &&
                way.LengthSquared() > 1e-6f)
            {
                place = Matrix4x4.CreateRotationY(MathF.Atan2(way.X, way.Y));
            }

            place.Translation = position + (new Vector3(place.M21, place.M22, place.M23) * start.GroundOffset);
            return (place, start.Clip, !start.IsGone);
        });
    }

    private float? Find(Vector3 place, float above, float below)
    {
        var top = place.Y + above;
        var bottom = place.Y - below;
        float? found = null;
        foreach (var (a, b, c) in _triangles)
        {
            if (HeightAt(a, b, c, place.X, place.Z) is { } height && height <= top && height >= bottom && (found is null || height > found))
            {
                found = height;
            }
        }

        return found;
    }

    // Where a vertical line meets the triangle, or null when it misses or the triangle stands upright.
    private static float? HeightAt(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        var area = ((b.Z - c.Z) * (a.X - c.X)) + ((c.X - b.X) * (a.Z - c.Z));
        if (MathF.Abs(area) < 1e-6f)
        {
            return null;
        }

        var u = (((b.Z - c.Z) * (x - c.X)) + ((c.X - b.X) * (z - c.Z))) / area;
        var v = (((c.Z - a.Z) * (x - c.X)) + ((a.X - c.X) * (z - c.Z))) / area;
        var w = 1 - u - v;
        return u < 0 || v < 0 || w < 0 ? null : (u * a.Y) + (v * b.Y) + (w * c.Y);
    }
}
