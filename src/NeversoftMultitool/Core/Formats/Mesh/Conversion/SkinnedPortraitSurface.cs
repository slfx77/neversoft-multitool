using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Measures visible, indexed head corners in the current skinned pose.</summary>
internal static class SkinnedPortraitSurface
{
    internal static float? FacingAzimuth(ScenePoseWorkspace pose, int head, Vector3 bindForward)
    {
        var facing = Vector3.TransformNormal(bindForward, pose.GetSkinMatrices(0).Span[head]);
        return SkaterPortraitCamera.FacingAzimuth(facing);
    }

    internal static bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect, int head,
        Vector3 bindForward, bool requireHeadMajority, [NotNullWhen(true)] out CameraFrame? frame,
        CancellationToken token, string? meshNamePrefix = null, IReadOnlySet<int>? participatingJointNodes = null,
        Plane? minimumPlane = null)
    {
        frame = null;
        var forward = Vector3.TransformNormal(bindForward, pose.GetSkinMatrices(0).Span[head]);
        var baseline = SkaterPortraitCamera.CreateBaseline(fullActor, forward, aspect);
        if (baseline is null)
        {
            return false;
        }

        var minimum = new Vector2(float.PositiveInfinity);
        var maximum = new Vector2(float.NegativeInfinity);
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            var instance = pose.Instances[i];
            var mesh = pose.Document.Meshes[instance.MeshIndex];
            if (meshNamePrefix is not null && !mesh.Name.StartsWith(meshNamePrefix, StringComparison.Ordinal))
            {
                continue;
            }
            var primitive = mesh.Primitives[instance.PrimitiveIndex];
            if (instance.SkinIndex is not { } skin || skin < 0 ||
                pose.Document.Skins[skin].JointNodeIndices.Count <= head ||
                pose.Document.Skins[skin].JointNodeIndices[head] != pose.Document.Skins[0].JointNodeIndices[head] ||
                !pose.IsNodeVisible(instance.NodeIndex) ||
                primitive.SkinInfluences is not { } influences)
            {
                continue;
            }

            var positions = pose.GetWorldPositions(i).Span;
            var headCorners = 0;
            var surfaceMin = new Vector2(float.PositiveInfinity);
            var surfaceMax = new Vector2(float.NegativeInfinity);
            foreach (var index in primitive.Indices)
            {
                token.ThrowIfCancellationRequested();
                if (!IsHeadVertex(influences, index, head, pose.Document.Skins[skin].JointNodeIndices,
                        participatingJointNodes) || minimumPlane is { } plane && Plane.DotCoordinate(plane, positions[index]) < 0)
                {
                    continue;
                }
                var screen = SkaterPortraitCamera.Project(baseline.Pose, positions[index]);
                surfaceMin = Vector2.Min(surfaceMin, screen);
                surfaceMax = Vector2.Max(surfaceMax, screen);
                headCorners++;
            }

            if (headCorners > (requireHeadMajority ? primitive.Indices.Count / 2 : 0))
            {
                minimum = Vector2.Min(minimum, surfaceMin);
                maximum = Vector2.Max(maximum, surfaceMax);
            }
        }

        frame = SkaterPortraitCamera.Crop(baseline, minimum, maximum);
        return frame is not null;
    }

    /// <summary>Checks the same visible indexed single-joint surface used by the ordinary head crop.</summary>
    internal static bool HasHeadSurface(ScenePoseWorkspace pose, int head, string meshNamePrefix)
    {
        foreach (var instance in pose.Instances)
        {
            var mesh = pose.Document.Meshes[instance.MeshIndex];
            if (!mesh.Name.StartsWith(meshNamePrefix, StringComparison.Ordinal) ||
                instance.SkinIndex is not { } skin || skin < 0 ||
                pose.Document.Skins[skin].JointNodeIndices.Count <= head ||
                pose.Document.Skins[skin].JointNodeIndices[head] != pose.Document.Skins[0].JointNodeIndices[head] ||
                !pose.IsNodeVisible(instance.NodeIndex))
            {
                continue;
            }
            var primitive = mesh.Primitives[instance.PrimitiveIndex];
            if (primitive.SkinInfluences is { } influences && primitive.Indices.Any(index =>
                    IsHeadVertex(influences, index, head, pose.Document.Skins[skin].JointNodeIndices, null)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A fallback group admits positive participation; the default retains its strict majority rule.</summary>
    private static bool IsHeadVertex(SceneSkinInfluences influences, int vertex, int head,
        IReadOnlyList<int> palette, IReadOnlySet<int>? participatingJointNodes)
    {
        var start = vertex * influences.InfluencesPerVertex;
        for (var slot = start; slot < start + influences.InfluencesPerVertex; slot++)
        {
            var joint = influences.JointIndices[slot];
            if (participatingJointNodes is null
                    ? joint == head && influences.Weights[slot] > .5f
                    : influences.Weights[slot] > 0 && participatingJointNodes.Contains(palette[joint]))
            {
                return true;
            }
        }
        return false;
    }
}
