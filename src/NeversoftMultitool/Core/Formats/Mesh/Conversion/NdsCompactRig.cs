// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Folds per-draw operations that are constant in the originating bones list's frame.</summary>
internal sealed class NdsCompactRig
{
    private readonly Dictionary<int, JointOffset> _relations;

    private NdsCompactRig(Dictionary<int, Matrix4x4> bindMatrices, Dictionary<int, JointOffset> relations)
    {
        BindMatrices = bindMatrices;
        _relations = relations;
    }

    internal IReadOnlyDictionary<int, Matrix4x4> BindMatrices { get; }

    internal int OwnerOf(int draw) => _relations.TryGetValue(draw, out var relation) ? relation.Joint : draw;

    internal static NdsCompactRig? TryCreate(NdsGxInterpreter bind)
    {
        if (bind.BoneMatrices.Count == 0 ||
            bind.UsedMatrices.Values.Any(matrix => !NdsAnimatedModelWriter.TryInvertBind(matrix, out _)))
        {
            return null;
        }

        var bones = new Dictionary<int, Matrix4x4>();
        var relations = new Dictionary<int, JointOffset>();
        foreach (var (draw, matrix) in bind.UsedMatrices)
        {
            if (bind.BoneByDrawProvenance.TryGetValue(draw, out var joint) &&
                bind.BoneMatrices.TryGetValue(joint, out var parent) &&
                NdsAnimatedModelWriter.TryInvertBind(parent, out var inverse))
            {
                var offset = matrix * inverse;
                if (SameTransform(offset * parent, matrix))
                {
                    bones[joint] = parent;
                    relations.Add(draw, new JointOffset(joint, offset));
                    continue;
                }
            }

            bones[draw] = matrix;
        }

        return bones.Count < bind.UsedMatrices.Count ? new NdsCompactRig(bones, relations) : null;
    }

    /// <summary>Checks the constant relationship at every source sample before a compact rig can be published.</summary>
    internal bool MatchesPose(NdsGxInterpreter pose)
    {
        foreach (var (draw, relation) in _relations)
        {
            if (!pose.BoneByDrawProvenance.TryGetValue(draw, out var owner) || owner != relation.Joint ||
                !pose.BoneMatrices.TryGetValue(owner, out var parent) ||
                !pose.UsedMatrices.TryGetValue(draw, out var posedDraw) ||
                !SameTransform(relation.Offset * parent, posedDraw))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool TryGetMatrix(NdsGxInterpreter pose, int joint, out Matrix4x4 matrix)
    {
        return pose.BoneMatrices.TryGetValue(joint, out matrix) || pose.UsedMatrices.TryGetValue(joint, out matrix);
    }

    private static bool SameTransform(Matrix4x4 expected, Matrix4x4 actual)
    {
        const float tolerance = 1e-6f;
        var delta = expected - actual;
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                if (!(MathF.Abs(delta[row, column]) <= tolerance))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private readonly record struct JointOffset(int Joint, Matrix4x4 Offset);
}
