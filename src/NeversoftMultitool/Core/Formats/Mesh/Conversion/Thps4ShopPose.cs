// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Applies the original THPS4 shop animation component's active stance to a complete, keyed character pose.</summary>
internal static class Thps4ShopPose
{
    /// <summary>Adds the independently skinned shop item to the actor's selected, synchronized action.</summary>
    internal static void AttachSynchronizedProp(ModelDocument document, int skeletonIndex, SkaAnimation prop,
        string clipName, float duration)
    {
        if (document.Animations is not [var clip] || clip.Name != clipName ||
            !float.IsFinite(duration) || duration <= 0 || prop.Duration != duration ||
            prop.BoneTracks.Length != document.Skeletons[skeletonIndex].Bones.Count)
        {
            throw new InvalidDataException($"The shop item animation does not match '{clipName}' and its source rig.");
        }

        var before = clip.Channels.Count;
        SkaAnimationWriter.AppendTracks(clip, document.Skeletons[skeletonIndex], skeletonIndex, prop,
            preserveConstantChannels: true);
        if (clip.Channels.Count == before)
        {
            throw new InvalidDataException($"The shop item produced no animated channels for '{clipName}'.");
        }
    }

    internal static SkaAnimation Apply(SkaAnimation clip, Ps2Skeleton rig, bool flipped)
    {
        if (!flipped)
        {
            return clip;
        }

        if (rig.Version != 1 || rig.Bones.Length != clip.BoneTracks.Length)
        {
            throw new InvalidDataException("The stock shop flip requires its matching THPS4 V1 character rig and clip.");
        }

        var indices = new Dictionary<uint, int>();
        for (var i = 0; i < rig.Bones.Length; i++)
        {
            if (!indices.TryAdd(rig.Bones[i].NameChecksum, i))
            {
                throw new InvalidDataException("A duplicated bone prevents resolving the stock shop mirror pairs.");
            }
        }

        var partners = Enumerable.Range(0, rig.Bones.Length).ToArray();
        for (var i = 0; i < partners.Length; i++)
        {
            var bone = rig.Bones[i];
            if (bone.FlipChecksum == 0)
            {
                continue;
            }

            if (!indices.TryGetValue(bone.FlipChecksum, out var partner) ||
                partners[i] != i && partners[i] != partner || partners[partner] != partner && partners[partner] != i)
            {
                throw new InvalidDataException("The stock shop skeleton contains conflicting or unresolved mirror pairs.");
            }

            partners[i] = partner;
            partners[partner] = i;
        }
        var tracks = new SkaBoneTrack[rig.Bones.Length];
        for (var i = 0; i < tracks.Length; i++)
        {
            var sourceIndex = partners[i];
            var source = clip.BoneTracks[sourceIndex];
            if (source.BoneIndex != sourceIndex || source.TranslationKeys.Length == 0 || source.RotationKeys.Length == 0)
            {
                throw new InvalidDataException("The stock shop clip does not supply a complete indexed pose for mirroring.");
            }
            // Skate4.exe 0x478CB4 chooses the opposite joint when paired. Its local matrix routine at
            // 0x479537 reflects M12, M13, M21, M31 and TX. These are the equivalent decoded local Q/T keys.
            tracks[i] = new SkaBoneTrack
            {
                BoneIndex = i,
                RotationKeys = source.RotationKeys.Select(key => new SkaRotationKey(key.Time,
                    new Quaternion(key.Rotation.X, -key.Rotation.Y, -key.Rotation.Z, key.Rotation.W))).ToArray(),
                TranslationKeys = source.TranslationKeys.Select(key => new SkaTranslationKey(key.Time,
                    new Vector3(-key.Translation.X, key.Translation.Y, key.Translation.Z))).ToArray()
            };
        }
        return new SkaAnimation
        {
            Version = clip.Version,
            Flags = clip.Flags,
            Duration = clip.Duration,
            CustomKeys = clip.CustomKeys,
            BoneTracks = tracks,
            IsThps4PcCharacterAnimation = clip.IsThps4PcCharacterAnimation
        };
    }
}
