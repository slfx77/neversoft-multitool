// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the isolated head draw in the player's selection pose.</summary>
internal sealed record NdsSkaterPortrait(int MeshIndex, Vector3 Forward)
{
    internal static NdsSkaterPortrait? FromBody(NdsGxInterpreter interpreter) => FromDraws(interpreter, 3);

    internal static NdsSkaterPortrait? FromHead(NdsGxInterpreter interpreter) => FromDraws(interpreter, 1);

    private static NdsSkaterPortrait? FromDraws(NdsGxInterpreter interpreter, int expectedDraws)
    {
        // Each retail player body has independently textured legs, torso and head. Their material
        // order differs by skater. The head draw's lowest vertex is highest in the selection pose.
        var draws = interpreter.Groups.Where(group => group.Indices.Count > 0).ToArray();
        if (draws.Length != expectedDraws)
        {
            return null;
        }
        var head = draws.MaxBy(group => group.Vertices.Min(vertex => vertex.Position.Z))!;
        // Some collars use the neck joint. The head joint supplies the majority of the face draw.
        var joint = head.Vertices.GroupBy(vertex => vertex.Matrix).MaxBy(group => group.Count());
        if (joint is null || !interpreter.UsedMatrices.TryGetValue(joint.Key, out var matrix)) return null;
        // The face side of the retail atlas lies on the joint's local -Y axis.
        var native = Vector3.TransformNormal(-Vector3.UnitY, matrix);
        var forward = new Vector3(native.X, 0, -native.Y);
        return forward.LengthSquared() > 1e-8f ? new(Array.IndexOf(draws, head), Vector3.Normalize(forward)) : null;
    }

    internal bool TryFrame(ScenePoseWorkspace pose, Bounds3 bounds, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        frame = null;
        var baseline = SkaterPortraitCamera.CreateBaseline(bounds, Forward, aspect);
        if (baseline is null) return false;
        var minimum = new Vector2(float.PositiveInfinity);
        var maximum = new Vector2(float.NegativeInfinity);
        for (int i = 0; i < pose.Instances.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var instance = pose.Instances[i];
            if (instance.MeshIndex != MeshIndex || !pose.IsNodeVisible(instance.NodeIndex)) continue;
            foreach (var vertex in pose.GetWorldPositions(i).Span)
            {
                var point = SkaterPortraitCamera.Project(baseline.Pose, vertex);
                minimum = Vector2.Min(minimum, point);
                maximum = Vector2.Max(maximum, point);
            }
        }
        frame = SkaterPortraitCamera.Crop(baseline, minimum, maximum);
        return frame is not null;
    }

    internal CameraPose OpeningCamera() =>
        CameraPose.LookAt(Forward + .28f * Vector3.UnitY, Vector3.Zero, Vector3.UnitY);
}
