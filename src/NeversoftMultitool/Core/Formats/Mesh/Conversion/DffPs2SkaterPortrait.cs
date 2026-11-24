using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the evaluated head of the THPS3 male skater, with room for the top of his shoulders.</summary>
internal static class DffPs2SkaterPortrait
{
    private const int HeadJoint = 9;
    private const float HeadHeightFraction = .69f;
    private const float CrownMargin = .07f;

    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        frame = null;
        var scene = pose.Document;
        if (!pose.HasPose || !DffPs2SkinSceneAdapter.UsesNativeRoute(scene) ||
            scene.Skins.Count != 1 || scene.Skins[0].JointNodeIndices.Count != 29)
        {
            return false;
        }

        var joints = scene.Skins[0].JointNodeIndices;
        if (!scene.Nodes[joints[8]].Children.Contains(joints[HeadJoint]))
        {
            return false;
        }

        // The skater's bind-space face points along -Y. His evaluated head palette carries
        // that direction into the same world space as the currently visible face vertices.
        var forward = Vector3.TransformNormal(-Vector3.UnitY, pose.GetSkinMatrices(0).Span[HeadJoint]);
        var lengthSquared = forward.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-10f ||
            Vector3.Cross(forward, Vector3.UnitY).LengthSquared() < 1e-6f * lengthSquared)
        {
            return false;
        }
        var headAxes = new CameraPose(Vector3.Zero, forward, Vector3.UnitY);
        const float yaw = 18f * MathF.PI / 180f;
        const float pitch = 4f * MathF.PI / 180f;
        var eyeDirection = MathF.Cos(pitch) * (MathF.Cos(yaw) * headAxes.Forward + MathF.Sin(yaw) * headAxes.Right)
                         + MathF.Sin(pitch) * headAxes.Up;
        var baseline = CameraFraming.Orthographic(fullActor, eyeDirection, headAxes.Up, aspect, .01);
        var camera = baseline.Pose;
        var minimum = new Vector2(float.PositiveInfinity);
        var maximum = new Vector2(float.NegativeInfinity);
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            var instance = pose.Instances[i];
            var primitive = scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            if (instance.SkinIndex != 0 || !pose.IsNodeVisible(instance.NodeIndex) ||
                primitive.SkinInfluences is not { } influences)
            {
                continue;
            }

            // Body surfaces share some neck vertices with the head. Take only surfaces whose
            // indexed triangles are primarily attached to the head, independent of texture names.
            var positions = pose.GetWorldPositions(i).Span;
            var headCorners = 0;
            var surfaceMin = new Vector2(float.PositiveInfinity);
            var surfaceMax = new Vector2(float.NegativeInfinity);
            foreach (var index in primitive.Indices)
            {
                token.ThrowIfCancellationRequested();
                if (!IsHeadVertex(influences, index))
                {
                    continue;
                }
                var offset = positions[index] - camera.Position;
                var screen = new Vector2(Vector3.Dot(offset, camera.Right), Vector3.Dot(offset, camera.Up));
                surfaceMin = Vector2.Min(surfaceMin, screen);
                surfaceMax = Vector2.Max(surfaceMax, screen);
                headCorners++;
            }

            if (headCorners > primitive.Indices.Count / 2)
            {
                minimum = Vector2.Min(minimum, surfaceMin);
                maximum = Vector2.Max(maximum, surfaceMax);
            }
        }

        if (!(maximum.Y > minimum.Y))
        {
            return false;
        }
        var height = MathF.Max((maximum.Y - minimum.Y) / HeadHeightFraction, (maximum.X - minimum.X) / aspect);
        var centerX = (minimum.X + maximum.X) * .5f;
        var centerY = maximum.Y - (.5f - CrownMargin) * height;
        var eye = camera.Position + centerX * camera.Right + centerY * camera.Up;
        frame = new CameraFrame(CameraPose.FromBasis(eye, camera.Forward, camera.Right, camera.Up),
            CameraLens.Orthographic(height, baseline.Lens.Near, baseline.Lens.Far), aspect);
        return true;
    }

    private static bool IsHeadVertex(SceneSkinInfluences influences, int vertex)
    {
        var start = vertex * influences.InfluencesPerVertex;
        for (var slot = start; slot < start + influences.InfluencesPerVertex; slot++)
        {
            if (influences.JointIndices[slot] == HeadJoint && influences.Weights[slot] > .5f)
            {
                return true;
            }
        }
        return false;
    }
}
