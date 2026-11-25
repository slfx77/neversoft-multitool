// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Applies the local player's current stance to the selected THUG2 shop action, including its neutral channels.</summary>
internal static class Thug2XbxShopPose
{
    internal static SkaAnimation Apply(SkaAnimation clip, Ps2Skeleton rig, uint stance, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(rig);
        token.ThrowIfCancellationRequested();
        if (rig.Version != 2 || clip.BoneTracks.Length != rig.Bones.Length ||
            !SkaCompressedParser.IsThug2LooseFamily(clip.Version, clip.Flags))
        {
            throw new InvalidDataException("The shop action requires the matching THUG2 V2 character rig and indexed clip.");
        }
        if (stance == QbChecksum.HashLower("goofy"))
        {
            return clip;
        }
        if (stance != QbChecksum.HashLower("regular"))
        {
            throw new InvalidDataException("The shop profile has an unsupported stance.");
        }

        var partners = ReadPartners(rig);
        var tracks = new SkaBoneTrack[partners.Length];
        for (var i = 0; i < tracks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var partner = partners[i];
            var source = clip.BoneTracks[partner];
            if (source.BoneIndex != partner)
            {
                throw new InvalidDataException("The shop action does not use native rig order.");
            }
            var original = rig.Bones[partner];
            var destination = rig.Bones[i];
            // The flip controller runs on the assembled local pose (THUG2.exe 0x4E3170–0x4E3245).
            // A missing sparse key uses its source joint's neutral component. For additive T, the ordinary
            // writer will add the destination neutral, so express the mirrored pose relative to that joint.
            var mirroredRest = Mirror(original.LocalTranslation);
            var destinationOffset = clip.IsAdditiveTranslation ? destination.LocalTranslation : Vector3.Zero;
            var rotations = source.RotationKeys.Length == 0
                ? new[] { new SkaRotationKey(0, Mirror(original.LocalRotation)) }
                : source.RotationKeys.Select(key => new SkaRotationKey(key.Time, Mirror(key.Rotation))).ToArray();
            var translations = source.TranslationKeys.Length == 0
                ? new[] { new SkaTranslationKey(0, mirroredRest - destinationOffset) }
                : source.TranslationKeys.Select(key => new SkaTranslationKey(key.Time, clip.IsAdditiveTranslation
                    ? Mirror(original.LocalTranslation + key.Translation) - destinationOffset
                    : Mirror(key.Translation))).ToArray();
            tracks[i] = new SkaBoneTrack { BoneIndex = i, RotationKeys = rotations, TranslationKeys = translations };
        }
        return new SkaAnimation
        {
            Version = clip.Version,
            Flags = clip.Flags,
            Duration = clip.Duration,
            CustomKeys = clip.CustomKeys,
            BoneTracks = tracks
        };
    }

    private static int[] ReadPartners(Ps2Skeleton rig)
    {
        var indices = new Dictionary<uint, int>();
        var partners = new int[rig.Bones.Length];
        for (var i = 0; i < partners.Length; i++)
        {
            if (!indices.TryAdd(rig.Bones[i].NameChecksum, i))
            {
                throw new InvalidDataException("The shop rig has duplicate joint names.");
            }
            partners[i] = i;
        }
        for (var i = 0; i < partners.Length; i++)
        {
            var flip = rig.Bones[i].FlipChecksum;
            if (flip == 0)
            {
                continue;
            }
            if (!indices.TryGetValue(flip, out var other) || partners[i] != i && partners[i] != other ||
                partners[other] != other && partners[other] != i)
            {
                throw new InvalidDataException("The shop rig has a missing or conflicting mirror partner.");
            }
            partners[other] = i;
            partners[i] = other;
        }
        return partners;
    }

    private static Quaternion Mirror(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);
    private static Vector3 Mirror(Vector3 t) => new(-t.X, t.Y, t.Z);
}
