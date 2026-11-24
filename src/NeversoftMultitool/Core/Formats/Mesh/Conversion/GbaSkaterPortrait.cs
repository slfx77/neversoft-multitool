using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains the THPS2 roster's head points through per-outfit triangle grouping and morph sampling.</summary>
internal sealed class GbaSkaterPortrait
{
    private const int Body = 4;
    private const int BackOfHead = 54;
    private const int Nose = 58;
    private readonly Corner _back;
    private readonly Corner _nose;
    private readonly Corner[] _outline;

    private GbaSkaterPortrait(Corner back, Corner nose, Corner[] outline)
    {
        _back = back;
        _nose = nose;
        _outline = outline;
    }

    internal float? FacingAzimuth(ScenePoseWorkspace pose) =>
        pose.HasPose && _back.TryRead(pose, out var back) && _nose.TryRead(pose, out var nose)
            ? SkaterPortraitCamera.FacingAzimuth(nose - back) : null;

    internal bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        frame = null;
        token.ThrowIfCancellationRequested();
        if (!pose.HasPose || !_back.TryRead(pose, out var back) || !_nose.TryRead(pose, out var nose))
        {
            return false;
        }

        var baseline = SkaterPortraitCamera.CreateBaseline(fullActor, nose - back, aspect);
        if (baseline is null)
        {
            return false;
        }

        var minimum = new Vector2(float.PositiveInfinity);
        var maximum = new Vector2(float.NegativeInfinity);
        foreach (var corner in _outline)
        {
            token.ThrowIfCancellationRequested();
            if (!corner.TryRead(pose, out var point))
            {
                return false;
            }
            var screen = SkaterPortraitCamera.Project(baseline.Pose, point);
            minimum = Vector2.Min(minimum, screen);
            maximum = Vector2.Max(maximum, screen);
        }
        frame = SkaterPortraitCamera.Crop(baseline, minimum, maximum);
        return frame is not null;
    }

    private readonly record struct Corner(int Primitive, int Vertex)
    {
        public bool TryRead(ScenePoseWorkspace pose, out Vector3 position)
        {
            position = default;
            // The roster adapter copies the sole mesh and its primitive/corner order verbatim.
            if ((uint)Primitive >= (uint)pose.Instances.Count)
            {
                return false;
            }
            var instance = pose.Instances[Primitive];
            if (instance.MeshIndex != 0 || instance.PrimitiveIndex != Primitive || !pose.IsNodeVisible(instance.NodeIndex))
            {
                return false;
            }
            var positions = pose.GetWorldPositions(Primitive).Span;
            if ((uint)Vertex >= (uint)positions.Length)
            {
                return false;
            }
            position = positions[Vertex];
            return true;
        }
    }

    internal sealed class Builder
    {
        private readonly Dictionary<(int SubObject, int Vertex), Corner> _corners = [];

        internal void Record(GbaSkaterModel.Face face, int primitive, int start)
        {
            RecordVertex(face.SubObject, face.V0, primitive, start);
            RecordVertex(face.SubObject, face.V1, primitive, start + 1);
            RecordVertex(face.SubObject, face.V2, primitive, start + 2);
        }

        private void RecordVertex(int part, int vertex, int primitive, int corner)
        {
            // All 15 roster records share this indexed body. Slots 54–63 span the skull, chin
            // and nose; 66 and 87–90 complete its front. Parts 0 and 5 add a hood or ponytail
            // only when the character's mask actually emitted those triangles.
            if (part is 0 or 5 || part == Body && (vertex is >= 54 and <= 63 or 66 or >= 87 and <= 90))
            {
                _corners.TryAdd((part, vertex), new Corner(primitive, corner));
            }
        }

        internal GbaSkaterPortrait? Build()
        {
            if (!_corners.TryGetValue((Body, BackOfHead), out var back) || !_corners.TryGetValue((Body, Nose), out var nose))
            {
                return null;
            }
            return new GbaSkaterPortrait(back, nose, [.. _corners.Values]);
        }
    }
}
