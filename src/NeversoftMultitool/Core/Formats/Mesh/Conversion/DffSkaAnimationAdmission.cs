// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits complete THPS3 rpHAnim clips against their original keys before copying native transform tracks.</summary>
internal static class DffSkaAnimationAdmission
{
    private const uint Thps3RpHAnim = 1u << 31;

    /// <summary>Refuses lost channels, altered key values, unsupported events and ambiguous palette bindings.</summary>
    internal static string? Check(ModelDocument document, RenderWareDffNativeSource source, CancellationToken token)
    {
        if (source.SkaAnimations.Count != document.Animations.Count)
        {
            return "DFF native animation requires every selected original SKA clip.";
        }
        for (var clipIndex = 0; clipIndex < source.SkaAnimations.Count; clipIndex++)
        {
            token.ThrowIfCancellationRequested();
            var (name, original) = source.SkaAnimations[clipIndex];
            var clip = document.Animations[clipIndex];
            if ((original.Flags & Thps3RpHAnim) == 0 || !original.HasCompleteThps3Payload ||
                original.IsPlatformFormat || original.UsesCompressTable || original.IsThawFormat ||
                original.IsAdditiveTranslation || original.IsCameraData ||
                original.IsIntermediateFormat || original.NativePspPose is not null || original.CustomKeys.Length != 0 ||
                !float.IsFinite(original.Duration) || original.Duration <= 0 ||
                original.BoneTracks.Length != document.Skeletons[0].Bones.Count ||
                clip.Name != name || clip.MorphChannel is not null || clip.NativePspPose is not null)
            {
                return "DFF native animation requires a complete THPS3 rpHAnim clip without unrepresented events.";
            }

            var remaining = new Dictionary<(int Bone, ModelAnimationProperty Property), ModelAnimationChannel>();
            foreach (var channel in clip.Channels)
            {
                token.ThrowIfCancellationRequested();
                if (channel.SkeletonIndex != 0 || (uint)channel.BoneIndex >= (uint)original.BoneTracks.Length ||
                    channel.Property is not (ModelAnimationProperty.Rotation or ModelAnimationProperty.Translation) ||
                    channel.Interpolation != ModelAnimationInterpolation.Linear ||
                    !remaining.TryAdd((channel.BoneIndex, channel.Property), channel))
                {
                    return "DFF native animation contains an unsupported or duplicate transform channel.";
                }
            }
            for (var bone = 0; bone < original.BoneTracks.Length; bone++)
            {
                token.ThrowIfCancellationRequested();
                var track = original.BoneTracks[bone];
                if (track.BoneIndex != bone || track.TranslationKeys.Length == 0)
                {
                    return "DFF native animation requires original ordered tracks and authored translations.";
                }
                if (track.RotationKeys.Length == 0)
                {
                    // The original runtime has an implicit identity root Q, never a bind-rotation approximation.
                    var rootSlot = document.Skeletons[0].Bones[0].LocalTransform;
                    rootSlot.Translation = Vector3.Zero;
                    if (bone != 0 || rootSlot != Matrix4x4.Identity)
                    {
                        return "DFF native animation has an unrepresented implicit rotation.";
                    }
                }
                else if (!remaining.Remove((bone, ModelAnimationProperty.Rotation), out var rotation) ||
                         !RotationMatches(track.RotationKeys, rotation, original.Duration, token))
                {
                    return "DFF native animation must preserve every original rotation key.";
                }
                if (!remaining.Remove((bone, ModelAnimationProperty.Translation), out var translation) ||
                    !TranslationMatches(track.TranslationKeys, translation, original.Duration, token))
                {
                    return "DFF native animation must preserve every original translation key.";
                }
            }
            if (remaining.Count != 0)
            {
                return "DFF native animation contains channels absent from the original SKA.";
            }
        }
        return null;
    }

    /// <summary>Copies admitted channels unchanged, using the actual source duration and existing joint-node mapping.</summary>
    internal static SceneAnimation[] Copy(ModelDocument document, int firstJoint, CancellationToken token)
    {
        var source = (RenderWareDffNativeSource)document.NativeSource!;
        var result = new SceneAnimation[document.Animations.Count];
        for (var index = 0; index < result.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var clip = document.Animations[index];
            var tracks = new List<SceneTransformTrack>(clip.Channels.Count);
            foreach (var channel in clip.Channels)
            {
                token.ThrowIfCancellationRequested();
                tracks.Add(new SceneTransformTrack(firstJoint + channel.BoneIndex,
                    channel.Property == ModelAnimationProperty.Rotation
                        ? SceneTransformProperty.Rotation : SceneTransformProperty.Translation,
                    channel.Times, channel.Values, SceneInterpolation.Linear));
            }
            result[index] = new SceneAnimation(clip.Name, [], transformTracks: tracks,
                durationSeconds: source.SkaAnimations[index].Animation.Duration);
        }
        return result;
    }

    /// <summary>Qualifies one exact captured clip against the retained original channels, without admitting layered or foreign animation.</summary>
    internal static bool CanCapture(ModelDocument? source, SharedModelDocument scene, SceneCaptureState state)
    {
        if (source is null || scene.SourceFormat != "DFF" || !DffPs2SkinMeshes.SharesActorJoints(scene) ||
            state.AnimationLayers is { Count: > 0 } || scene.Animations.Count != source.Animations.Count ||
            DffSkinnedSceneAdapter.UnsupportedReason(source, CancellationToken.None,
                sourceCoordinateRoot: DffPs2SkinSceneAdapter.UsesNativeRoute(scene)) is not null)
        {
            return false;
        }
        if (state.ClipIndex is not { } clipIndex)
        {
            // The desktop transport can explicitly select Rest on a roster actor that also has an idle.
            return source.NativeSource is RenderWareDffNativeSource { GeometryTextures: not null } &&
                   DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene);
        }
        if ((uint)clipIndex >= (uint)scene.Animations.Count) return false;
        var clip = scene.Animations[clipIndex];
        var original = ((RenderWareDffNativeSource)source.NativeSource!).SkaAnimations[clipIndex];
        var channels = source.Animations[clipIndex].Channels;
        if (clip.Name != original.Name || clip.DurationSeconds != original.Animation.Duration ||
            state.ClipTimeSeconds > original.Animation.Duration || clip.TransformTracks.Count != channels.Count ||
            clip.MorphTracks.Count != 0 || clip.MatrixTracks.Count != 0 || clip.TransformBases.Count != 0 ||
            clip.PropertyTracks.Count != 0 || clip.MorphTargetTracks.Count != 0 || clip.EulerRotationTracks.Count != 0 ||
            clip.Clock is not null || clip.Events.Count != 0 || clip.SourcePolicy is not null)
        {
            return false;
        }
        var joints = scene.Skins[0].JointNodeIndices;
        for (var index = 0; index < channels.Count; index++)
        {
            var expected = channels[index];
            var actual = clip.TransformTracks[index];
            if ((uint)expected.BoneIndex >= (uint)joints.Count || actual.NodeIndex != joints[expected.BoneIndex] ||
                actual.Property != (expected.Property == ModelAnimationProperty.Rotation
                    ? SceneTransformProperty.Rotation : SceneTransformProperty.Translation) ||
                actual.Interpolation != SceneInterpolation.Linear || actual.Clock is not null ||
                actual.State != SceneAnimationChannelState.Keyed ||
                !expected.Times.SequenceEqual(actual.Times) || !expected.Values.SequenceEqual(actual.Values))
            {
                return false;
            }
        }
        return true;
    }

    private static bool RotationMatches(SkaRotationKey[] keys, ModelAnimationChannel channel, float duration,
        CancellationToken token)
    {
        if (channel.Times.Length != keys.Length || channel.Values.Length != checked(keys.Length * 4))
        {
            return false;
        }
        var previous = Quaternion.Identity;
        for (var index = 0; index < keys.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var key = keys[index];
            if (!TimeMatches(key.Time, channel.Times, index, duration))
            {
                return false;
            }
            var value = Quaternion.Conjugate(Quaternion.Normalize(key.Rotation));
            var dot = value.X * previous.X + value.Y * previous.Y + value.Z * previous.Z + value.W * previous.W;
            if (index > 0 && dot < 0)
            {
                value = -value;
            }
            var offset = index * 4;
            if (!Same(value.X, channel.Values[offset]) || !Same(value.Y, channel.Values[offset + 1]) ||
                !Same(value.Z, channel.Values[offset + 2]) || !Same(value.W, channel.Values[offset + 3]))
            {
                return false;
            }
            previous = value;
        }
        return true;
    }

    private static bool TranslationMatches(SkaTranslationKey[] keys, ModelAnimationChannel channel, float duration,
        CancellationToken token)
    {
        if (channel.Times.Length != keys.Length || channel.Values.Length != checked(keys.Length * 3))
        {
            return false;
        }
        for (var index = 0; index < keys.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var key = keys[index];
            if (!TimeMatches(key.Time, channel.Times, index, duration))
            {
                return false;
            }
            var offset = index * 3;
            if (!Same(key.Translation.X, channel.Values[offset]) || !Same(key.Translation.Y, channel.Values[offset + 1]) ||
                !Same(key.Translation.Z, channel.Values[offset + 2]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TimeMatches(float time, float[] times, int index, float duration) =>
        Same(time, times[index]) && time >= 0 && time <= duration && (index == 0 || time > times[index - 1]);

    private static bool Same(float expected, float actual) => float.IsFinite(expected) &&
        BitConverter.SingleToInt32Bits(expected) == BitConverter.SingleToInt32Bits(actual);
}
