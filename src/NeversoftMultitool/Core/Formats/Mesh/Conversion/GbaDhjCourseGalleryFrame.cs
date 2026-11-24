using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the starting stretch of a downhill course from its road edges and centreline.</summary>
internal sealed record GbaDhjCourseGalleryFrame(Vector3 Eye, Vector3 Target, float RoadScale)
{
    internal static GbaDhjCourseGalleryFrame? Read(ReadOnlySpan<byte> rom, GbaDhjCourse.CourseInfo course)
    {
        var knots = GbaDhjCourse.ReadCentreLine(rom, course);
        if (knots.Length < 3) return null;
        var left = GbaDhjCourse.ReadLeftEdge(rom, course);
        var right = GbaDhjCourse.ReadRightEdge(rom, course);
        // The first edge pair corresponds to centreline knot 1. Knot 0 can be far
        // from the starting line (Course 00) or share its coordinates (Course 01).
        var start = Position(knots[1]);
        var scale = left.Length > 0 && right.Length > 0
            ? HorizontalDistance(GbaDhjCourseGeometryWriter.ToGlb(left[0]), GbaDhjCourseGeometryWriter.ToGlb(right[0]))
            // The bonus course has one edge. Size its view from the distance between stations.
            : 2 * HorizontalDistance(start, Position(knots[2]));
        if (scale <= 0) return null;

        var eyeOnRoad = SampleOpening(knots, 0.5f * scale);
        var target = SampleOpening(knots, 3f * scale);
        if (eyeOnRoad is not { } ground || target is not { } aim || HorizontalDistance(ground, aim) < 0.01f * scale)
            return null;
        return new GbaDhjCourseGalleryFrame(ground + Vector3.UnitY * (0.65f * scale), aim, scale);
    }

    internal CameraFrame Create(Bounds3 fullCourse, float aspect)
    {
        var far = (float)(Vector3.Distance(Eye, fullCourse.Center) + fullCourse.Radius + RoadScale);
        return new CameraFrame(CameraPose.LookAt(Eye, Target, Vector3.UnitY),
            CameraLens.Perspective(62f * MathF.PI / 180f, RoadScale * .02f, far), aspect);
    }

    private static Vector3? SampleOpening(GbaDhjCourse.CentrePoint[] knots, float distance)
    {
        var from = Position(knots[1]);
        for (var i = 2; i < knots.Length; i++)
        {
            var to = Position(knots[i]);
            var length = Vector3.Distance(from, to);
            if (length > 0 && distance <= length) return Vector3.Lerp(from, to, distance / length);
            distance -= length;
            from = to;
        }
        return null;
    }

    private static Vector3 Position(GbaDhjCourse.CentrePoint knot) => new(knot.X, knot.Y, -(float)knot.Z);
    private static float HorizontalDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
