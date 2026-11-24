using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Tracks cartridge head landmarks through triangle grouping and pose sampling.</summary>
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

    internal static GbaSkaterPortrait? FromSource(ModelNativeSource? source) => source switch
    {
        GbaModelNativeSource skater => skater.Portrait,
        GbaThps3RiderNativeSource rider => rider.Portrait,
        GbaThps4RiderNativeSource rider => rider.Portrait,
        GbaS3DNativeSource rider => rider.Portrait,
        GbaDhjRiderNativeSource rider => rider.Portrait,
        _ => null
    };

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
        private readonly int _headPart;
        private readonly int _backVertex;
        private readonly int _noseVertex;
        private readonly bool[]? _globalHeadVertices;

        internal Builder() : this(Body, BackOfHead, Nose) { }

        private Builder(int headPart, int backVertex, int noseVertex, bool[]? globalHeadVertices = null)
        {
            _headPart = headPart;
            _backVertex = backVertex;
            _noseVertex = noseVertex;
            _globalHeadVertices = globalHeadVertices;
        }

        // DHJ's last rigid group also contains the shirt. Across the 24 original skins the
        // centre chin touches UV (29,14); (24,9) is the opposing seam on the back of the head.
        internal static Builder? ForDhjRider(GbaDhjModel.ModelInfo model, IReadOnlyList<GbaDhjModel.Vertex> vertices)
        {
            const int headGroup = GbaDhjModel.GroupCount - 1;
            if (model.VertexCounts.Length != GbaDhjModel.GroupCount || vertices.Count != model.VertexCount)
            {
                return null;
            }
            var first = vertices.Count - model.VertexCounts[headGroup];
            var chin = FindCentreSeam(vertices, first, 29, 14);
            var back = FindCentreSeam(vertices, first, 24, 9);
            if (chin < 0 || back < 0 || vertices[chin].Y >= vertices[back].Y)
            {
                return null;
            }
            var head = new bool[vertices.Count];
            for (var index = first; index < head.Length; index++)
            {
                head[index] = vertices[index].Z >= vertices[chin].Z;
            }
            return new Builder(headGroup, back, chin, head);
        }

        private static int FindCentreSeam(IReadOnlyList<GbaDhjModel.Vertex> vertices, int first, byte u, byte v)
        {
            var found = -1;
            for (var index = first; index < vertices.Count; index++)
            {
                var point = vertices[index];
                if (point.X != 0 || point.U != u || point.V != v)
                {
                    continue;
                }
                if (found >= 0 && (point.Y != vertices[found].Y || point.Z != vertices[found].Z))
                {
                    return -1;
                }
                found = index;
            }
            return found;
        }

        internal static Builder? ForThps3Rider(GbaThps3RiderModel.ModelInfo model,
            IReadOnlyList<GbaThps3RiderModel.Face> faces)
        {
            // The animated AT3E body uses one global index space. Its 21x21 face chart
            // puts vertex 22 on the nose and vertex 20 at both ends of the rear seam.
            if (model.Rider is not { Animated: true, Part0Verts: 115, Part1Verts: 24, Part0Faces: 215, Part1Faces: 28 })
            {
                return null;
            }
            var head = new bool[model.Rider.Part0Verts];
            foreach (var face in faces)
            {
                // Groups 4–6 attach to the head. Only their emitted corners reach Record,
                // so a hidden accessory cannot change the crop for the selected outfit.
                var faceChart = OnFaceChart(face.T0) && OnFaceChart(face.T1) && OnFaceChart(face.T2);
                if (face.Part == 0 && (faceChart || face.Flag is 4 or 5 or 6))
                {
                    if ((uint)face.V0 >= head.Length || (uint)face.V1 >= head.Length || (uint)face.V2 >= head.Length)
                    {
                        return null;
                    }
                    head[face.V0] = head[face.V1] = head[face.V2] = true;
                }
            }
            return new Builder(0, 20, 22, head);
        }

        private static bool OnFaceChart(GbaThps3RiderModel.TexCoord texel) =>
            texel.U < 21 * 4 && texel.V < 21 * 4;

        // THPS4 rider zero: vertex 8 maps to nose texel (10,10); vertex 6 sits on the back seam.
        internal static Builder ForThps4Rider() => new(1, 6, 8);

        // In both v11 head layouts the nose is at face texel (42,41) in 6.2 fixed point.
        // Its opposite vertex lies on the unwrap seam across the back of the skull.
        internal static Builder? ForS3DRider(int partCount) => partCount switch
        {
            4 => new Builder(1, 6, 8), // Underground and American Sk8land share this head.
            7 => new Builder(0, 7, 10), // Underground 2.
            _ => null
        };

        internal void Record(GbaSkaterModel.Face face, int primitive, int start)
            => Record(face.SubObject, face.V0, face.V1, face.V2, primitive, start);

        internal void Record(int part, int v0, int v1, int v2, int primitive, int start)
        {
            RecordVertex(part, v0, primitive, start);
            RecordVertex(part, v1, primitive, start + 1);
            RecordVertex(part, v2, primitive, start + 2);
        }

        private void RecordVertex(int part, int vertex, int primitive, int corner)
        {
            if (_globalHeadVertices is { } head)
            {
                // Some cartridges use global indices, including faces crossing rigid-group boundaries.
                if ((uint)vertex < (uint)head.Length && head[vertex])
                {
                    _corners.TryAdd((_headPart, vertex), new Corner(primitive, corner));
                }
                return;
            }
            // All 15 roster records share this indexed body. Slots 54–63 span the skull, chin
            // and nose; 66 and 87–90 complete its front. Parts 0 and 5 add a hood or ponytail
            // only when the character's mask actually emitted those triangles.
            var include = _headPart == Body
                ? part is 0 or 5 || part == Body && (vertex is >= 54 and <= 63 or 66 or >= 87 and <= 90)
                : part == _headPart;
            if (include)
            {
                _corners.TryAdd((part, vertex), new Corner(primitive, corner));
            }
        }

        internal GbaSkaterPortrait? Build()
        {
            if (!_corners.TryGetValue((_headPart, _backVertex), out var back) ||
                !_corners.TryGetValue((_headPart, _noseVertex), out var nose))
            {
                return null;
            }
            return new GbaSkaterPortrait(back, nose, [.. _corners.Values]);
        }
    }
}
