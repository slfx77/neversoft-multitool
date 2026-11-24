using System.Numerics;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The gallery's angled face-and-shoulders view; each source format supplies its own head geometry.</summary>
internal static class SkaterPortraitCamera
{
    private const float HeadHeightFraction = .69f;
    private const float CrownMargin = .07f;

    internal static float? FacingAzimuth(Vector3 facing)
    {
        var horizontal = facing.X * facing.X + facing.Z * facing.Z;
        return float.IsFinite(horizontal) && horizontal > 1e-10f
            ? MathF.Atan2(-facing.Z, facing.X) * (180f / MathF.PI) : null;
    }

    public static CameraFrame? CreateBaseline(Bounds3 fullActor, Vector3 forward, float aspect)
    {
        var lengthSquared = forward.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-10f ||
            Vector3.Cross(forward, Vector3.UnitY).LengthSquared() < 1e-6f * lengthSquared)
        {
            return null;
        }

        var headAxes = new CameraPose(Vector3.Zero, forward, Vector3.UnitY);
        const float yaw = 18f * MathF.PI / 180f;
        const float pitch = 4f * MathF.PI / 180f;
        var eyeDirection = MathF.Cos(pitch) * (MathF.Cos(yaw) * headAxes.Forward + MathF.Sin(yaw) * headAxes.Right)
                         + MathF.Sin(pitch) * headAxes.Up;
        return CameraFraming.Orthographic(fullActor, eyeDirection, headAxes.Up, aspect, .01);
    }

    public static Vector2 Project(CameraPose camera, Vector3 point)
    {
        var offset = point - camera.Position;
        return new Vector2(Vector3.Dot(offset, camera.Right), Vector3.Dot(offset, camera.Up));
    }

    public static CameraFrame? Crop(CameraFrame baseline, Vector2 minimum, Vector2 maximum)
    {
        if (!(maximum.Y > minimum.Y))
        {
            return null;
        }
        var aspect = baseline.AspectRatio;
        var camera = baseline.Pose;
        var height = MathF.Max((maximum.Y - minimum.Y) / HeadHeightFraction, (maximum.X - minimum.X) / aspect);
        var centerX = (minimum.X + maximum.X) * .5f;
        var centerY = maximum.Y - (.5f - CrownMargin) * height;
        var eye = camera.Position + centerX * camera.Right + centerY * camera.Up;
        return new CameraFrame(CameraPose.FromBasis(eye, camera.Forward, camera.Right, camera.Up),
            CameraLens.Orthographic(height, baseline.Lens.Near, baseline.Lens.Far), aspect);
    }
}
