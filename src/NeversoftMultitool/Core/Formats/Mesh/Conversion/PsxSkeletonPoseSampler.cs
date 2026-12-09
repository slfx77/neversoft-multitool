// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Evaluates the world transforms of a document skeleton's leading bones at rest or at a clip time.</summary>
/// <remarks>
///     A channel replaces its component of the bone's rest translation, rotation or scale; the local transform is scale,
///     then rotation, then translation, and a bone's world is its local times its parent's world, in row vectors, as a
///     glTF consumer and the native hierarchy compose them. A step channel holds each key until the next; a linear one
///     interpolates, rotations along the shorter arc. Worlds are in skeleton space: the skeleton's root transform is not
///     applied, as it is not in the inverse binds.
/// </remarks>
internal sealed class PsxSkeletonPoseSampler
{
    private readonly int _boneCount;
    private readonly int[] _parents;
    private readonly (Vector3 Scale, Quaternion Rotation, Vector3 Translation)[] _rest;

    /// <summary>Reads the rest components of the first bones of a skeleton.</summary>
    /// <param name="skeleton">The document skeleton.</param>
    /// <param name="boneCount">How many leading bones are evaluated; their parents must lie among them.</param>
    internal PsxSkeletonPoseSampler(ModelSkeleton skeleton, int boneCount)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentOutOfRangeException.ThrowIfNegative(boneCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(boneCount, skeleton.Bones.Count);
        _boneCount = boneCount;
        _parents = new int[boneCount];
        _rest = new (Vector3, Quaternion, Vector3)[boneCount];
        for (var bone = 0; bone < boneCount; bone++)
        {
            var source = skeleton.Bones[bone];
            var parent = source.ParentIndex;
            _parents[bone] = parent >= 0 && parent < boneCount && parent != bone ? parent : -1;
            _rest[bone] = ModelTransformDecomposition.TryDecomposeFiniteAffine(
                source.LocalTransform, out var scale, out var rotation, out var translation)
                ? (scale, rotation, translation)
                : (Vector3.One, Quaternion.Identity, source.LocalTransform.Translation);
        }
    }

    /// <summary>The channels of one clip that move the evaluated bones of one skeleton.</summary>
    /// <param name="animation">The clip.</param>
    /// <param name="skeletonIndex">The skeleton.</param>
    /// <param name="boneCount">The evaluated leading bones.</param>
    /// <returns>Each channel by its bone and property; a later duplicate replaces an earlier one, as in playback.</returns>
    internal static Dictionary<(int Bone, ModelAnimationProperty Property), ModelAnimationChannel> Channels(
        ModelAnimation animation, int skeletonIndex, int boneCount)
    {
        var channels = new Dictionary<(int, ModelAnimationProperty), ModelAnimationChannel>();
        foreach (var channel in animation.Channels)
        {
            if (channel.SkeletonIndex == skeletonIndex && channel.BoneIndex >= 0 && channel.BoneIndex < boneCount &&
                channel.KeyCount > 0 && channel.Values.Length >= channel.KeyCount * channel.ValueStride)
            {
                channels[(channel.BoneIndex, channel.Property)] = channel;
            }
        }

        return channels;
    }

    /// <summary>The world transforms at rest.</summary>
    /// <returns>One world per evaluated bone.</returns>
    internal Matrix4x4[] Rest()
    {
        return Compose(bone => _rest[bone]);
    }

    /// <summary>The world transforms at one time of a clip.</summary>
    /// <param name="channels">The clip's channels (<see cref="Channels" />).</param>
    /// <param name="time">The time in seconds.</param>
    /// <returns>One world per evaluated bone.</returns>
    internal Matrix4x4[] Sample(
        IReadOnlyDictionary<(int Bone, ModelAnimationProperty Property), ModelAnimationChannel> channels, float time)
    {
        return Compose(bone =>
        {
            var (scale, rotation, translation) = _rest[bone];
            if (channels.TryGetValue((bone, ModelAnimationProperty.Scale), out var scaleChannel))
            {
                scale = SampleVector(scaleChannel, time);
            }

            if (channels.TryGetValue((bone, ModelAnimationProperty.Rotation), out var rotationChannel))
            {
                rotation = SampleRotation(rotationChannel, time);
            }

            if (channels.TryGetValue((bone, ModelAnimationProperty.Translation), out var translationChannel))
            {
                translation = SampleVector(translationChannel, time);
            }

            return (scale, rotation, translation);
        });
    }

    private Matrix4x4[] Compose(Func<int, (Vector3 Scale, Quaternion Rotation, Vector3 Translation)> local)
    {
        var worlds = new Matrix4x4[_boneCount];
        var state = new byte[_boneCount];
        for (var bone = 0; bone < _boneCount; bone++)
        {
            World(bone);
        }

        return worlds;

        Matrix4x4 World(int bone)
        {
            if (state[bone] == 2)
            {
                return worlds[bone];
            }

            // A parent cycle is cut where it closes, which leaves that bone at the root.
            state[bone] = 1;
            var (scale, rotation, translation) = local(bone);
            var matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) *
                         Matrix4x4.CreateTranslation(translation);
            var parent = _parents[bone];
            worlds[bone] = parent >= 0 && state[parent] != 1 ? matrix * World(parent) : matrix;
            state[bone] = 2;
            return worlds[bone];
        }
    }

    private static Vector3 SampleVector(ModelAnimationChannel channel, float time)
    {
        var (lower, upper, amount) = Locate(channel, time);
        var a = ReadVector(channel.Values, lower);
        return upper == lower ? a : Vector3.Lerp(a, ReadVector(channel.Values, upper), amount);
    }

    private static Quaternion SampleRotation(ModelAnimationChannel channel, float time)
    {
        var (lower, upper, amount) = Locate(channel, time);
        var a = ReadRotation(channel.Values, lower);
        return upper == lower ? a : Quaternion.Normalize(Quaternion.Slerp(a, ReadRotation(channel.Values, upper), amount));
    }

    /// <summary>The keys around a time and the linear amount between them; a step channel stays on the lower key.</summary>
    private static (int Lower, int Upper, float Amount) Locate(ModelAnimationChannel channel, float time)
    {
        var times = channel.Times;
        var last = times.Length - 1;
        if (last == 0 || time <= times[0])
        {
            return (0, 0, 0f);
        }

        if (time >= times[last])
        {
            return (last, last, 0f);
        }

        var found = Array.BinarySearch(times, time);
        if (found >= 0)
        {
            return (found, found, 0f);
        }

        var upper = ~found;
        var lower = upper - 1;
        if (channel.Interpolation == ModelAnimationInterpolation.Step)
        {
            return (lower, lower, 0f);
        }

        var span = times[upper] - times[lower];
        return (lower, upper, span > 0f ? (time - times[lower]) / span : 0f);
    }

    private static Vector3 ReadVector(float[] values, int key)
    {
        var offset = key * 3;
        return new Vector3(values[offset], values[offset + 1], values[offset + 2]);
    }

    private static Quaternion ReadRotation(float[] values, int key)
    {
        var offset = key * 4;
        var rotation = new Quaternion(values[offset], values[offset + 1], values[offset + 2], values[offset + 3]);
        return rotation.LengthSquared() > 0f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
    }
}
