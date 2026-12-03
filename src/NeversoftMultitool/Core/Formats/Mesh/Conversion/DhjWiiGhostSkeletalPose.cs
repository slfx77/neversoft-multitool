// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Lowers the retail ghost's per-update Source and blend results to joint matrix tracks.</summary>
internal static class DhjWiiGhostSkeletalPose
{
    internal static IEnumerable<SceneMatrixTrack> CreateTracks(DhjWiiGhostRig rig, SceneSkin skin,
        IReadOnlyList<SceneNode> nodes, IReadOnlyList<float> updateOrdinals,
        IReadOnlyList<DhjWiiGhostFrameSample> frames, CancellationToken token)
    {
        var sourceBoneCount = rig.BoneMap.SourceBoneCount;
        if (skin.JointNodeIndices.Count != rig.NeutralTransforms.Length
            || rig.BoneMap.MappedBoneCount != sourceBoneCount)
        {
            throw new InvalidDataException("The Wii ghost actor is missing original animation joints.");
        }
        ValidateClips(frames, sourceBoneCount, token);
        for (var joint = 0; joint < skin.JointNodeIndices.Count; joint++)
        {
            var drivenByClip = joint < sourceBoneCount;
            if (drivenByClip && rig.BoneMap[joint] != joint)
            {
                throw new InvalidDataException("The Wii ghost Source requires the reference's joint order on the actor rig.");
            }

            var node = skin.JointNodeIndices[joint];
            var rest = nodes[node].LocalTransform;
            var neutral = rig.NeutralTransforms[joint];
            var matrices = new Matrix4x4[frames.Count];
            for (var i = 0; i < frames.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var frame = frames[i];
                if (!drivenByClip)
                {
                    // The second Ghost_StaticAnimTree child initializes actor-only physics joints
                    // from the serialized SKE tables whenever the tree advances.
                    matrices[i] = i == 0 && frame.TreeSuspended ? rest : neutral;
                }
                else
                {
                    matrices[i] = frame.AnimationBranches.Count == 0
                        ? rest
                        : EvaluateJoint(frame.AnimationBranches, joint, neutral.Translation);
                }
            }
            yield return new SceneMatrixTrack(node, updateOrdinals, matrices, SceneMatrixInterpolation.PreviousKey);
        }
    }

    private static void ValidateClips(IReadOnlyList<DhjWiiGhostFrameSample> frames, int bones, CancellationToken token)
    {
        var checkedClips = new HashSet<SkaAnimation>();
        foreach (var frame in frames)
        {
            token.ThrowIfCancellationRequested();
            foreach (var branch in frame.AnimationBranches)
            {
                if (branch.Source?.Animation is not { } animation)
                {
                    throw new InvalidDataException($"Wii ghost animation cue {branch.Cue:X8} has no unambiguous Source clip.");
                }
                if (checkedClips.Add(animation) && (!animation.IsThawFormat || !animation.IsCompressedTime
                    || !animation.UsesCompressTable || !animation.IsAdditiveTranslation
                    || (animation.Flags & SkaFile.FlagPartialAnim) != 0 || animation.BoneTracks.Length != bones))
                {
                    throw new InvalidDataException($"Wii ghost animation {branch.Source.Asset:X8} has an unsupported Source track layout.");
                }
            }
        }
    }

    private static Matrix4x4 EvaluateJoint(IReadOnlyList<DhjWiiGhostBranch> branches, int joint, Vector3 neutral)
    {
        var (rotation, translation) = SampleBranch(branches[0], joint, neutral);
        for (var index = 1; index < branches.Count; index++)
        {
            var weight = 1f - branches[index - 1].Retention;
            if (weight == 0f)
            {
                continue;
            }
            var (nextRotation, nextTranslation) = SampleBranch(branches[index], joint, neutral);
            rotation = Quaternion.Lerp(rotation, nextRotation, weight);
            translation = Vector3.Lerp(translation, nextTranslation, weight);
        }

        // PSMTXQuat accounts for the input norm. Exact packed endpoints can have a norm above one.
        var matrix = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        matrix.Translation = translation;
        return matrix;
    }

    private static (Quaternion Rotation, Vector3 Translation) SampleBranch(DhjWiiGhostBranch branch,
        int joint, Vector3 neutral)
    {
        var track = branch.Source!.Animation!.BoneTracks[joint];
        var tick = branch.ClipSeconds!.Value * 60f;
        var rotation = Sample(track.RotationKeys, tick, Quaternion.Identity,
            static key => key.Time, static key => key.Rotation, Quaternion.Lerp);
        var delta = Sample(track.TranslationKeys, tick, Vector3.Zero,
            static key => key.Time, static key => key.Translation, Vector3.Lerp);
        return (rotation, neutral + delta);
    }

    private static TValue Sample<TKey, TValue>(TKey[] keys, float tick, TValue empty,
        Func<TKey, float> seconds, Func<TKey, TValue> value, Func<TValue, TValue, float, TValue> interpolate)
    {
        if (keys.Length == 0)
        {
            return empty;
        }

        // The compressed decoder exposes integer timestamps divided by 60. Recover those integers
        // before comparing with the Wii's floating point tick, so exact knots retain their packed values.
        var lower = 0;
        var upper = keys.Length - 1;
        while (lower < upper)
        {
            var mid = lower + (upper - lower) / 2;
            if (MathF.Round(seconds(keys[mid]) * 60f) < tick)
            {
                lower = mid + 1;
            }
            else
            {
                upper = mid;
            }
        }
        var right = keys[lower];
        var rightTick = MathF.Round(seconds(right) * 60f);
        if (lower == 0 || tick >= rightTick)
        {
            return value(right);
        }
        var left = keys[lower - 1];
        var leftTick = MathF.Round(seconds(left) * 60f);
        return interpolate(value(left), value(right), (tick - leftTick) / (rightTick - leftTick));
    }
}
