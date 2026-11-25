// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the posed THPS4 human head and shoulders independently of the board position.</summary>
internal static class Thps4PcSkaterPortrait
{
    private const int HeadJoint = 5;

    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        frame = null;
        return HasSkaterHead(pose) && SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, HeadJoint, Vector3.UnitZ,
            requireHeadMajority: false, out frame, token);
    }

    internal static float? FacingAzimuth(ScenePoseWorkspace pose) =>
        HasSkaterHead(pose) ? SkinnedPortraitSurface.FacingAzimuth(pose, HeadJoint, Vector3.UnitZ) : null;

    private static bool HasSkaterHead(ScenePoseWorkspace pose) =>
        pose.HasPose && Thps4PcSkaterSceneAdapter.UsesNativeRoute(pose.Document) &&
        pose.Document.Skins is [{ JointNodeIndices.Count: Thps4PcSkaterSceneAdapter.JointCount }, ..];
}
