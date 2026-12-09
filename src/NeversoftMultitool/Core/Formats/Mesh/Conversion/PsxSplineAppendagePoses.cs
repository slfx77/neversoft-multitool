// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes the channels that move a spline boss's added joints through every clip of the document.</summary>
/// <remarks>
///     The game rebuilds the tentacles and the tail from the controller boxes every frame the boss is active (Doctor
///     Octopus's AI tick 0x80101E70 calls the builder 0x801026F0; Scorpion's update 0x80125AE8 calls 0x80125874). At
///     each key time of a clip the skeleton is evaluated as the clip moves it (<see cref="PsxSkeletonPoseSampler" />),
///     the construction is computed from the controllers' origins (<see cref="PsxSplineAppendageFrames" />), and each
///     added joint gets its point as translation and its frame, turned back by its rest frame, as rotation. The keys keep
///     the clip's interpolation: step for a PlayStation clip, which holds every frame for a tick.
/// </remarks>
internal static class PsxSplineAppendagePoses
{
    /// <summary>Adds the joints' channels to every clip of the skeleton.</summary>
    /// <param name="document">The parsed character with its clips written.</param>
    /// <param name="skeletonIndex">The character skeleton.</param>
    /// <param name="file">The parsed character file.</param>
    /// <param name="chains">The discovered controller chains.</param>
    internal static void Bake(ModelDocument document, int skeletonIndex, PsxMeshFile file,
        IReadOnlyList<PsxSplineControllerChain> chains)
    {
        ArgumentNullException.ThrowIfNull(document);
        if ((uint)skeletonIndex >= (uint)document.Skeletons.Count ||
            PsxSplineAppendageRig.TryCreate(file, chains) is not { } rig ||
            !rig.IsBuiltOn(document.Skeletons[skeletonIndex]))
        {
            return;
        }

        var sampler = new PsxSkeletonPoseSampler(document.Skeletons[skeletonIndex], rig.FirstBone);
        var rest = PsxSplineAppendageFrames.Evaluate(rig, sampler.Rest());
        foreach (var animation in document.Animations)
        {
            // Only these channels move the added joints; a clip that names more bones than the file has gives none.
            animation.Channels.RemoveAll(channel =>
                channel.SkeletonIndex == skeletonIndex && channel.BoneIndex >= rig.FirstBone);
            var channels = PsxSkeletonPoseSampler.Channels(animation, skeletonIndex, rig.FirstBone);
            if (channels.Count == 0)
            {
                continue;
            }

            var times = channels.Values.SelectMany(static channel => channel.Times).Distinct().Order().ToArray();
            var interpolation = channels.Values.All(static channel =>
                channel.Interpolation == ModelAnimationInterpolation.Step)
                ? ModelAnimationInterpolation.Step
                : ModelAnimationInterpolation.Linear;
            AddChannels(animation, skeletonIndex, rig, rest, sampler, channels, times, interpolation);
        }
    }

    private static void AddChannels(ModelAnimation animation, int skeletonIndex, PsxSplineAppendageRig rig,
        PsxSplineAppendageFrames.Frame[] rest, PsxSkeletonPoseSampler sampler,
        IReadOnlyDictionary<(int Bone, ModelAnimationProperty Property), ModelAnimationChannel> channels,
        float[] times, ModelAnimationInterpolation interpolation)
    {
        var translations = new float[rig.BoneCount][];
        var rotations = new float[rig.BoneCount][];
        var unbind = new Quaternion[rig.BoneCount];
        for (var joint = 0; joint < rig.BoneCount; joint++)
        {
            translations[joint] = new float[times.Length * 3];
            rotations[joint] = new float[times.Length * 4];
            unbind[joint] = Quaternion.Conjugate(rest[joint].Rotation);
        }

        var previous = new Quaternion[rig.BoneCount];
        for (var key = 0; key < times.Length; key++)
        {
            var frames = PsxSplineAppendageFrames.Evaluate(rig, sampler.Sample(channels, times[key]));
            for (var joint = 0; joint < rig.BoneCount; joint++)
            {
                // The rest frame lives in the bound vertices, so the joint turns by the key's frame against it.
                var rotation = Quaternion.Normalize(frames[joint].Rotation * unbind[joint]);
                if (key > 0 && Quaternion.Dot(previous[joint], rotation) < 0f)
                {
                    rotation = Quaternion.Negate(rotation);
                }

                previous[joint] = rotation;
                var position = frames[joint].Position;
                translations[joint][key * 3] = position.X;
                translations[joint][key * 3 + 1] = position.Y;
                translations[joint][key * 3 + 2] = position.Z;
                rotations[joint][key * 4] = rotation.X;
                rotations[joint][key * 4 + 1] = rotation.Y;
                rotations[joint][key * 4 + 2] = rotation.Z;
                rotations[joint][key * 4 + 3] = rotation.W;
            }
        }

        for (var joint = 0; joint < rig.BoneCount; joint++)
        {
            animation.Channels.Add(new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = rig.FirstBone + joint,
                Property = ModelAnimationProperty.Translation,
                Times = times.ToArray(),
                Values = translations[joint],
                Interpolation = interpolation
            });
            animation.Channels.Add(new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = rig.FirstBone + joint,
                Property = ModelAnimationProperty.Rotation,
                Times = times.ToArray(),
                Values = rotations[joint],
                Interpolation = interpolation
            });
        }
    }
}
