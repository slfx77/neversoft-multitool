// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>Shapes the rails a player drew and the posts under them, the way the rail editor bends its two models.</summary>
/// <remarks>
///     THUG source, Sk/Components/RailEditorComponent.cpp: <c>s_calculate_rail_sector_vertex_coords</c>,
///     <c>s_generate_end_vert_positions</c> and <c>CEditedRailPoint::UpdateRailGeometry</c> and <c>UpdatePostGeometry</c>. The
///     vertex lists are the PS2 ones; the Xbox and GameCube models have other orders. The angle is the script value
///     <c>RailEditorMaxJoinAngle</c>, the same in Underground and Underground 2.
/// </remarks>
internal static class ThugParkRails
{
    /// <summary>The scene object a rail is bent from.</summary>
    internal const string RailObject = "Sk5Ed_RA_Dynamic";

    /// <summary>The scene object a post is stretched from.</summary>
    internal const string PostObject = "Sk5Ed_RAp_Dynamic";

    /// <summary>The height of the rail model.</summary>
    internal const float RailHeight = 2.625f;

    private const int RailVertices = 22;
    private const int PostVertices = 14;
    private const float SteepestSlope = 0.99999f;
    private const float Tolerance = 0.01f;

    private static readonly float LeastJoinCosine = MathF.Cos(MathF.PI * 120 / 180);

    // The same corner of the rail at either end, the top one first.
    private static readonly int[] StartVertices = [2, 19, 0, 4, 11, 17, 21, 1, 3, 13, 15];
    private static readonly int[] EndVertices = [7, 18, 9, 5, 10, 16, 20, 8, 6, 12, 14];
    private static readonly int[] PostBottomVertices = [1, 3, 5, 7, 9, 10, 11, 12, 13];

    /// <summary>Whether the rail model has the corners the rail editor expects.</summary>
    internal static bool IsRailModel(ReadOnlySpan<Vector3> model)
    {
        if (model.Length != RailVertices)
        {
            return false;
        }

        for (var corner = 0; corner < StartVertices.Length; corner++)
        {
            var (start, end) = (model[StartVertices[corner]], model[EndVertices[corner]]);
            if (start.Y != end.Y || start.Z != end.Z)
            {
                return false;
            }
        }

        return Math.Abs(model[StartVertices[0]].Y - model[StartVertices[^1]].Y - RailHeight) < Tolerance;
    }

    /// <summary>Whether the post model has the corners the rail editor expects, with its origin in the middle.</summary>
    internal static bool IsPostModel(ReadOnlySpan<Vector3> model)
    {
        if (model.Length != PostVertices)
        {
            return false;
        }

        var (lowest, highest) = HeightsOf(model);
        return highest > 0 && Math.Abs(lowest + highest) < Tolerance;
    }

    /// <summary>The corners of every piece of one rail.</summary>
    /// <param name="points">The rail's points in the order the save holds them.</param>
    /// <param name="model">The vertices of the rail model.</param>
    /// <remarks>Two pieces share their corners where they meet, unless the rail turns back on itself there.</remarks>
    internal static IReadOnlyList<Vector3[]> Rails(IReadOnlyList<ThugParkRailPoint> points, ReadOnlySpan<Vector3> model)
    {
        var rails = new List<Vector3[]>();
        for (var index = 1; index < points.Count; index++)
        {
            var start = points[index - 1].Position;
            var end = points[index].Position;
            var rail = model.ToArray();
            var before = index > 1 ? points[index - 2].Position : start;
            var isJoined = index > 1 && Vector3.Dot(Direction(start - before), Direction(end - start)) >= LeastJoinCosine;
            SetEnd(rail, StartVertices, start, isJoined ? (start - before + (end - start)) / 2 : end - start);
            if (isJoined)
            {
                for (var corner = 0; corner < StartVertices.Length; corner++)
                {
                    rails[^1][EndVertices[corner]] = rail[StartVertices[corner]];
                }
            }

            SetEnd(rail, EndVertices, end, end - start);
            rails.Add(rail);
        }

        return rails;
    }

    /// <summary>The vertices of every post of one rail.</summary>
    /// <param name="points">The rail's points in the order the save holds them.</param>
    /// <param name="model">The vertices of the post model.</param>
    /// <param name="ground">The height of the ground at a place.</param>
    internal static IEnumerable<Vector3[]> Posts(IReadOnlyList<ThugParkRailPoint> points, Vector3[] model,
        Func<float, float, float> ground)
    {
        var half = HeightsOf(model).Highest;
        for (var index = 0; index < points.Count; index++)
        {
            var place = points[index].Position;
            var height = place.Y - ground(place.X, place.Z);
            if (!points[index].HasPost || height < RailHeight)
            {
                continue;
            }

            // Where two pieces of rail meet, their faces lean and the rail is less high.
            var railHeight = RailHeight;
            if (index > 0 && index < points.Count - 1)
            {
                var lean = Direction((points[index + 1].Position - points[index - 1].Position) / 2).Y;
                railHeight *= MathF.Sqrt(1 - lean * lean);
            }

            yield return Post(model, place, half + railHeight, height - railHeight - half * 2,
                index > 0 ? place - points[index - 1].Position : null);
        }
    }

    private static Vector3[] Post(Vector3[] model, Vector3 place, float down, float stretch, Vector3? along)
    {
        var post = model.Select(vertex => vertex - new Vector3(0, down, 0)).ToArray();
        foreach (var vertex in PostBottomVertices)
        {
            post[vertex].Y -= stretch;
        }

        if (along is { } rail)
        {
            var direction = Direction(rail with { Y = 0 });
            for (var vertex = 0; vertex < post.Length; vertex++)
            {
                var point = post[vertex];
                post[vertex] = new Vector3(direction.X * point.X - direction.Z * point.Z, point.Y,
                    direction.Z * point.X + direction.X * point.Z);
            }
        }

        for (var vertex = 0; vertex < post.Length; vertex++)
        {
            post[vertex] += place;
        }

        return post;
    }

    // Turns one end of the rail to face along a direction, with the rail's apex on the point.
    private static void SetEnd(Vector3[] rail, int[] corners, Vector3 point, Vector3 along)
    {
        var origin = rail[corners[0]];
        var forward = Direction(along);
        var side = Math.Abs(forward.Y) > SteepestSlope ? Vector3.UnitZ : Direction(Vector3.Cross(Vector3.UnitY, forward));
        var up = Direction(Vector3.Cross(forward, side));
        foreach (var corner in corners)
        {
            var offset = rail[corner] - origin;
            rail[corner] = forward * offset.X + up * offset.Y + side * offset.Z + point;
        }
    }

    private static (float Lowest, float Highest) HeightsOf(ReadOnlySpan<Vector3> model)
    {
        var (lowest, highest) = (float.MaxValue, float.MinValue);
        foreach (var vertex in model)
        {
            lowest = Math.Min(lowest, vertex.Y);
            highest = Math.Max(highest, vertex.Y);
        }

        return (lowest, highest);
    }

    private static Vector3 Direction(Vector3 vector) => vector == Vector3.Zero ? vector : Vector3.Normalize(vector);
}
