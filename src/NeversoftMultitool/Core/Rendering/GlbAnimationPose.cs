// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Evaluates native and standard GLB animation transforms for the software renderer.</summary>
internal static class GlbAnimationPose
{
    internal static Matrix4x4 EvaluateAnimatedWorldMatrix(
        Node node, Animation animation, float time)
    {
        var cache = AnimationKeyframeCache.Build(animation);
        return EvaluateWorldMatrix(node, cache, time);
    }

    internal static Dictionary<int, Matrix4x4>? EvaluateNativePose(ModelRoot model, Animation? animation, float time)
    {
        if (animation?.Extras is not JsonObject extras
            || !extras.TryGetPropertyValue(PspNativePoseAnimation.MetadataKey, out var json))
        {
            return null;
        }

        var pose = PspNativePoseAnimation.FromJson(json, model.LogicalNodes.Count, out var nodes);
        for (var i = 0; i < nodes.Length; i++)
        {
            var parent = model.LogicalNodes[nodes[i]].VisualParent;
            if (pose.Parents[i] < 0
                    ? parent != null && nodes.Contains(parent.LogicalIndex)
                    : parent?.LogicalIndex != nodes[pose.Parents[i]])
            {
                throw new InvalidDataException("PSP native pose does not match the emitted node hierarchy.");
            }
        }

        var matrices = pose.Evaluate(time);
        return nodes.Select((node, index) => (node, matrix: matrices[index]))
            .ToDictionary(pair => pair.node, pair => pair.matrix);
    }

    internal static Matrix4x4 GetWorldTransform(
        Node node, Animation? animation = null, float time = 0f,
        IReadOnlyDictionary<int, Matrix4x4>? nativeLocals = null)
    {
        var transform = GetLocalTransform(node, animation, time, nativeLocals);
        var current = node.VisualParent;
        while (current != null)
        {
            transform *= GetLocalTransform(current, animation, time, nativeLocals);
            current = current.VisualParent;
        }

        return transform;
    }

    private static Matrix4x4 GetLocalTransform(
        Node node, Animation? animation, float time, IReadOnlyDictionary<int, Matrix4x4>? nativeLocals)
    {
        if (nativeLocals != null && nativeLocals.TryGetValue(node.LogicalIndex, out var native))
        {
            return native;
        }

        if (animation == null)
        {
            return node.LocalMatrix;
        }

        var curves = node.GetCurveSamplers(animation);
        return curves.HasTransformCurves
            ? curves.GetLocalTransform(time).Matrix
            : node.LocalMatrix;
    }

    private static Matrix4x4 EvaluateWorldMatrix(
        Node node, AnimationKeyframeCache cache, float time)
    {
        var localMatrix = EvaluateLocalMatrix(node, cache, time);
        var current = node.VisualParent;
        while (current != null)
        {
            localMatrix *= EvaluateLocalMatrix(current, cache, time);
            current = current.VisualParent;
        }

        return localMatrix;
    }

    private static Matrix4x4 EvaluateLocalMatrix(
        Node node, AnimationKeyframeCache cache, float time)
    {
        var idx = node.LogicalIndex;

        var translation = cache.SampleTranslation(idx, time) ?? node.LocalTransform.Translation;
        var rotation = cache.SampleRotation(idx, time) ?? node.LocalTransform.Rotation;
        var scale = cache.SampleScale(idx, time) ?? node.LocalTransform.Scale;

        return Matrix4x4.CreateScale(scale)
               * Matrix4x4.CreateFromQuaternion(rotation)
               * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>
    ///     Pre-cached animation keyframe arrays indexed by node LogicalIndex.
    ///     Provides SLERP for rotation and LERP for translation/scale,
    ///     replacing SharpGLTF's built-in NLERP quaternion interpolation.
    /// </summary>
    private sealed class AnimationKeyframeCache
    {
        private readonly Dictionary<int, RotationTrack> _rotations = new();
        private readonly Dictionary<int, VectorTrack> _scales = new();
        private readonly Dictionary<int, VectorTrack> _translations = new();

        public static AnimationKeyframeCache Build(Animation animation)
        {
            var cache = new AnimationKeyframeCache();
            foreach (var channel in animation.Channels)
            {
                var nodeIdx = channel.TargetNode.LogicalIndex;
                switch (channel.TargetNodePath)
                {
                    case PropertyPath.rotation:
                        {
                            var sampler = channel.GetRotationSampler();
                            cache._rotations[nodeIdx] = new RotationTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                    case PropertyPath.translation:
                        {
                            var sampler = channel.GetTranslationSampler();
                            cache._translations[nodeIdx] = new VectorTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                    case PropertyPath.scale:
                        {
                            var sampler = channel.GetScaleSampler();
                            cache._scales[nodeIdx] = new VectorTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                }
            }

            return cache;
        }

        public Quaternion? SampleRotation(int nodeIdx, float time)
        {
            if (!_rotations.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            var keys = track.Keys;
            if (keys.Length == 1)
            {
                return keys[0].Value;
            }

            if (time <= keys[0].Time)
            {
                return keys[0].Value;
            }

            if (time >= keys[^1].Time)
            {
                return keys[^1].Value;
            }

            for (var i = 0; i < keys.Length - 1; i++)
            {
                if (time < keys[i + 1].Time)
                {
                    if (track.Step)
                    {
                        return keys[i].Value;
                    }

                    var t = (time - keys[i].Time) / (keys[i + 1].Time - keys[i].Time);
                    return Quaternion.Slerp(keys[i].Value, keys[i + 1].Value, t);
                }
            }

            return keys[^1].Value;
        }

        public Vector3? SampleTranslation(int nodeIdx, float time)
        {
            if (!_translations.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            return SampleVector3(track, time);
        }

        public Vector3? SampleScale(int nodeIdx, float time)
        {
            if (!_scales.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            return SampleVector3(track, time);
        }

        private static Vector3 SampleVector3(VectorTrack track, float time)
        {
            var keys = track.Keys;
            if (keys.Length == 1)
            {
                return keys[0].Value;
            }

            if (time <= keys[0].Time)
            {
                return keys[0].Value;
            }

            if (time >= keys[^1].Time)
            {
                return keys[^1].Value;
            }

            for (var i = 0; i < keys.Length - 1; i++)
            {
                if (time < keys[i + 1].Time)
                {
                    if (track.Step)
                    {
                        return keys[i].Value;
                    }

                    var t = (time - keys[i].Time) / (keys[i + 1].Time - keys[i].Time);
                    return Vector3.Lerp(keys[i].Value, keys[i + 1].Value, t);
                }
            }

            return keys[^1].Value;
        }

        private readonly record struct RotationTrack(
            (float Time, Quaternion Value)[] Keys,
            bool Step);

        private readonly record struct VectorTrack(
            (float Time, Vector3 Value)[] Keys,
            bool Step);
    }
}
