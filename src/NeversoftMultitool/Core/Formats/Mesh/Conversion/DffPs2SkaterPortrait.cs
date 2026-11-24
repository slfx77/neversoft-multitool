using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the evaluated head of the THPS3 male skater, with room for the top of his shoulders.</summary>
internal static class DffPs2SkaterPortrait
{
    private const int HeadJoint = 9;

    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        frame = null;
        // Body surfaces share neck vertices with the head. Only use surfaces primarily bound to the head.
        return HasSkaterHead(pose) && SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, HeadJoint, -Vector3.UnitY,
            requireHeadMajority: true, out frame, token);
    }

    internal static float? FacingAzimuth(ScenePoseWorkspace pose) =>
        HasSkaterHead(pose) ? SkinnedPortraitSurface.FacingAzimuth(pose, HeadJoint, -Vector3.UnitY) : null;

    private static bool HasSkaterHead(ScenePoseWorkspace pose)
    {
        var scene = pose.Document;
        if (!pose.HasPose || !DffPs2SkinSceneAdapter.UsesNativeRoute(scene) ||
            !DffPs2SkinMeshes.SharesActorJoints(scene) || scene.Skins[0].JointNodeIndices.Count != 29) return false;
        var joints = scene.Skins[0].JointNodeIndices;
        return scene.Nodes[joints[8]].Children.Contains(joints[HeadJoint]);
    }
}
