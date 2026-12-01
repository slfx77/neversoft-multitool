// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the posed skater head and shoulders independently of the board position.</summary>
internal static class XbxShopSkaterPortrait
{
    private const int NeckJoint = 4;
    private const int Thug2NeckJoint = 27;

    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        frame = null;
        if (!HasSkaterHead(pose))
        {
            return false;
        }
        if (Project8HeadJoint(pose) is { } project8Head)
        {
            var headNode = pose.Document.Skins[0].JointNodeIndices[project8Head];
            return SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, project8Head, Vector3.UnitZ,
                requireHeadMajority: false, out frame, token, participatingJointNodes: HeadSubtree(pose, headNode, token));
        }
        if (pose.Document.SourceFormat == XbxShopSkaterSceneAdapter.ThawXenFormat)
        {
            return SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, ThawXenSkaterModel.HeadJoint, Vector3.UnitZ,
                requireHeadMajority: false, out frame, token, meshNamePrefix: "head__");
        }
        if (IsUnderground2(pose))
        {
            if (SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, XbxShopSkaterSceneAdapter.Thug2HeadJoint, Vector3.UnitZ,
                    requireHeadMajority: false, out frame, token, meshNamePrefix: Thug2XbxSkaterModel.BodyPrefix))
            {
                return true;
            }
            return TryNeckSupportedHead(pose, fullActor, aspect, out frame, token);
        }
        if (SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, XbxShopSkaterSceneAdapter.Thps4HeadJoint, Vector3.UnitZ,
                requireHeadMajority: false, out frame, token))
        {
            return true;
        }
        // Caballero's face and hat are weighted to the neck. Only measure the equipped head for this binding.
        return SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, NeckJoint, Vector3.UnitZ,
            requireHeadMajority: false, out frame, token, meshNamePrefix: "head__");
    }

    internal static float? FacingAzimuth(ScenePoseWorkspace pose)
    {
        if (!HasSkaterHead(pose))
        {
            return null;
        }
        if (Project8HeadJoint(pose) is { } project8Head)
        {
            return SkinnedPortraitSurface.FacingAzimuth(pose, project8Head, Vector3.UnitZ);
        }
        if (pose.Document.SourceFormat == XbxShopSkaterSceneAdapter.ThawXenFormat)
        {
            return SkinnedPortraitSurface.FacingAzimuth(pose, ThawXenSkaterModel.HeadJoint, Vector3.UnitZ);
        }
        var joint = XbxShopSkaterSceneAdapter.Thps4HeadJoint;
        if (IsUnderground2(pose))
        {
            joint = SkinnedPortraitSurface.HasHeadSurface(pose, XbxShopSkaterSceneAdapter.Thug2HeadJoint,
                Thug2XbxSkaterModel.BodyPrefix) ? XbxShopSkaterSceneAdapter.Thug2HeadJoint : Thug2NeckJoint;
        }
        return SkinnedPortraitSurface.FacingAzimuth(pose, joint, Vector3.UnitZ);
    }

    /// <summary>Uses the source neck/head boundary when facial geometry is shared with the chest instead of the head joint.</summary>
    private static bool TryNeckSupportedHead(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        frame = null;
        var palette = pose.Document.Skins[0].JointNodeIndices;
        var neckNode = palette[Thug2NeckJoint];
        var headNode = palette[XbxShopSkaterSceneAdapter.Thug2HeadJoint];
        var world = pose.WorldMatrices.Span;
        var neck = world[neckNode].Translation;
        var up = world[headNode].Translation - neck;
        if (!float.IsFinite(up.LengthSquared()) || up.LengthSquared() <= 1e-10f)
        {
            return false;
        }
        up = Vector3.Normalize(up);
        var nodes = HeadSubtree(pose, headNode, token);
        nodes.Add(neckNode);
        return SkinnedPortraitSurface.TryFrame(pose, fullActor, aspect, Thug2NeckJoint, Vector3.UnitZ,
            requireHeadMajority: false, out frame, token, meshNamePrefix: Thug2XbxSkaterModel.BodyPrefix,
            participatingJointNodes: nodes, minimumPlane: new Plane(up, -Vector3.Dot(up, neck)));
    }

    private static HashSet<int> HeadSubtree(ScenePoseWorkspace pose, int headNode, CancellationToken token)
    {
        var nodes = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(headNode);
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Add(node))
            {
                foreach (var child in pose.Document.Nodes[node].Children)
                {
                    pending.Push(child);
                }
            }
        }
        return nodes;
    }

    private static bool IsUnderground2(ScenePoseWorkspace pose) =>
        pose.Document.SourceFormat is XbxShopSkaterSceneAdapter.Thug2Format or XbxShopSkaterSceneAdapter.RemixFormat;

    private static int? Project8HeadJoint(ScenePoseWorkspace pose) => pose.Document.SourceFormat switch
    {
        XbxShopSkaterSceneAdapter.P8PspFormat => PspProject8SkaterPortraitModel.HeadJoint,
        XbxShopSkaterSceneAdapter.P8Ps3Format or XbxShopSkaterSceneAdapter.P8XenFormat => P8SkaterModel.HeadJoint,
        _ => null
    };

    private static bool HasSkaterHead(ScenePoseWorkspace pose) =>
        pose.HasPose && XbxShopSkaterSceneAdapter.UsesNativeRoute(pose.Document) &&
        pose.Document.Skins is [{ JointNodeIndices.Count: >= XbxShopSkaterSceneAdapter.JointCount } first, ..] &&
        (Project8HeadJoint(pose) is not { } head || first.JointNodeIndices.Count > head);
}
