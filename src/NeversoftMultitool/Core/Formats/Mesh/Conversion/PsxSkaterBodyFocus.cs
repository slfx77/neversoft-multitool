// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The body to frame when a player-select pose parks the separately animated board away from its skater.</summary>
internal sealed class PsxSkaterBodyFocus(Bounds3 body, bool[] boardJoints)
{
    internal Bounds3 Body { get; } = body;

    // A body-board stitch remains part of the body. Only a vertex entirely carried by the board is excluded.
    internal bool IsBoardVertex(ScenePrimitive primitive, int vertex) => IsBoard(primitive.SkinInfluences!, vertex, boardJoints);

    internal static PsxSkaterBodyFocus? ForView(ScenePoseWorkspace pose, float? azimuth, bool objectReview, CancellationToken token)
    {
        if (azimuth.HasValue || objectReview || !pose.HasPose || pose.Document.SourceFormat != "PSX" ||
            pose.Document.Skins.Count != 1) return null;
        var joints = pose.Document.Skins[0].JointNodeIndices;
        var boards = joints.Where(node => pose.Document.Nodes[node].Name.EndsWith("_board", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (boards.Length != 1) return null;
        var boardNodes = new HashSet<int>();
        var descendants = new Stack<int>();
        descendants.Push(boards[0]);
        while (descendants.TryPop(out var node))
        {
            if (!boardNodes.Add(node)) continue;
            foreach (var child in pose.Document.Nodes[node].Children) descendants.Push(child);
        }
        var boardJoints = joints.Select(boardNodes.Contains).ToArray();
        var bodyMin = new Vector3(float.PositiveInfinity);
        var bodyMax = new Vector3(float.NegativeInfinity);
        var boardMin = bodyMin;
        var boardMax = bodyMax;
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var instance = pose.Instances[i];
            if (!pose.IsNodeVisible(instance.NodeIndex)) continue;
            var primitive = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            if (instance.SkinIndex != 0 || primitive.SkinInfluences is not { } influences) return null;
            var positions = pose.GetWorldPositions(i).Span;
            foreach (var index in primitive.Indices)
            {
                var p = positions[index];
                if (IsBoard(influences, index, boardJoints))
                {
                    boardMin = Vector3.Min(boardMin, p);
                    boardMax = Vector3.Max(boardMax, p);
                }
                else
                {
                    bodyMin = Vector3.Min(bodyMin, p);
                    bodyMax = Vector3.Max(bodyMax, p);
                }
            }
        }
        if (bodyMin.X > bodyMax.X || boardMin.X > boardMax.X) return null;
        var body = new Bounds3(bodyMin, bodyMax);
        var board = new Bounds3(boardMin, boardMax);
        // A deck under the feet or in the hands stays in frame. Disjoint enclosing spheres mean
        // the accessory is separated from the body even after allowing for both complete extents.
        return Vector3.Distance(body.Center, board.Center) > body.Radius + board.Radius
            ? new PsxSkaterBodyFocus(body, boardJoints) : null;
    }

    private static bool IsBoard(SceneSkinInfluences influences, int vertex, bool[] boardJoints)
    {
        var first = vertex * influences.InfluencesPerVertex;
        for (var slot = first; slot < first + influences.InfluencesPerVertex; slot++)
            if (influences.Weights[slot] > 0 && !boardJoints[influences.JointIndices[slot]]) return false;
        return true;
    }
}
