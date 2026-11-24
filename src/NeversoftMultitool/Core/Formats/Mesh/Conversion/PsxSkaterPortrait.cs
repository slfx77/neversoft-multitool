using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the posed face of a PSX skater whose source skeleton identifies its head.</summary>
internal static class PsxSkaterPortrait
{
    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        frame = null;
        var head = FindHead(pose);
        // Texture batches may mix the face with clothing or the board. Use the indexed head corners.
        return head >= 0 && SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, head, Vector3.UnitZ,
            requireHeadMajority: false, out frame, token);
    }

    /// <summary>Horizontal azimuth of the posed face, in native PNG camera coordinates.</summary>
    internal static float? FacingAzimuth(ScenePoseWorkspace pose)
    {
        var head = FindHead(pose);
        if (head < 0) return null;
        // The original PSX skater faces +Z at bind. PNG cameras orbit from +X toward -Z.
        var facing = Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[head]);
        var horizontal = facing.X * facing.X + facing.Z * facing.Z;
        return float.IsFinite(horizontal) && horizontal > 1e-10f
            ? MathF.Atan2(-facing.Z, facing.X) * (180f / MathF.PI) : null;
    }

    private static int FindHead(ScenePoseWorkspace pose)
    {
        var scene = pose.Document;
        if (!pose.HasPose || scene.SourceFormat != "PSX" || scene.Skins.Count != 1)
        {
            return -1;
        }

        var joints = scene.Skins[0].JointNodeIndices;
        var head = -1;
        for (var i = 0; i < joints.Count; i++)
        {
            if (!scene.Nodes[joints[i]].Name.EndsWith("_head", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (head >= 0)
            {
                return -1;
            }
            head = i;
        }

        return head;
    }
}
