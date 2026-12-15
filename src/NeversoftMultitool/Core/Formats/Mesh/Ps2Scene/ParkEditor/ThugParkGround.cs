// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>Finds the ground of a park from the collision of its parts.</summary>
/// <remarks>
///     THUG source, Sk/Components/RailEditorComponent.cpp: <c>CEditedRailPoint::FindGroundY</c> takes the first surface below
///     a point high above the rail, and height zero where there is none.
/// </remarks>
internal sealed class ThugParkGround
{
    // Gfx/nxflags.h mFD_NON_COLLIDABLE, which the game's line checks ignore.
    private const ushort NonCollidable = 0x10;

    private readonly List<(ThugParkPart Part, ColObject Collision)> _parts = [];

    /// <summary>Places the collision of every part that has any.</summary>
    internal ThugParkGround(IEnumerable<ThugParkPart> parts, IReadOnlyDictionary<uint, ColObject> collision)
    {
        foreach (var part in parts)
        {
            if (collision.TryGetValue(part.SceneObject, out var shape))
            {
                _parts.Add((part, shape));
            }
        }
    }

    /// <summary>The height of the highest surface at a place.</summary>
    internal float HeightAt(float x, float z)
    {
        var highest = float.NegativeInfinity;
        foreach (var (part, shape) in _parts)
        {
            var point = part.FromPark(new Vector3(x, 0, z));
            if (point.X < shape.BBoxMin.X || point.X > shape.BBoxMax.X || point.Z < shape.BBoxMin.Z || point.Z > shape.BBoxMax.Z)
            {
                continue;
            }

            foreach (var face in shape.Faces)
            {
                if ((face.Flags & NonCollidable) == 0 && HeightOn(shape.Vertices[face.V0], shape.Vertices[face.V1],
                        shape.Vertices[face.V2], point.X, point.Z) is { } height)
                {
                    highest = Math.Max(highest, height + part.Position.Y);
                }
            }
        }

        return float.IsNegativeInfinity(highest) ? 0 : highest;
    }

    // Where a vertical line crosses a triangle. A triangle seen edge-on has no such place.
    private static float? HeightOn(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        var area = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
        if (area == 0)
        {
            return null;
        }

        var second = ((x - a.X) * (c.Z - a.Z) - (c.X - a.X) * (z - a.Z)) / area;
        var third = ((b.X - a.X) * (z - a.Z) - (x - a.X) * (b.Z - a.Z)) / area;
        return second >= 0 && third >= 0 && second + third <= 1 ? a.Y + second * (b.Y - a.Y) + third * (c.Y - a.Y) : null;
    }
}
