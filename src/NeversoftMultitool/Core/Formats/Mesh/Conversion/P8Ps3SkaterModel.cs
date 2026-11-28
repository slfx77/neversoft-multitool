// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The PS3 model-viewer character with its authored physical rig, appearance scale and default action.</summary>
internal static class P8Ps3SkaterModel
{
    internal const int HeadJoint = 58;

    internal static ModelDocument Build(P8Ps3SkaterCatalog.Entry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var target = SkaAnimationSourceRig.Load(entry.Skeleton);
        var source = SkaAnimationSourceRig.Load(entry.AnimationSkeleton);
        if (!target.IsExactLaterPs3 || !source.IsExactLaterPs3)
        {
            throw new InvalidDataException("The Project 8 character and its action require their original PS3 rigs.");
        }
        var map = SkaQbKeyBoneMap.Create(source.Skeleton, target.Skeleton);
        var bytes = entry.Idle.ReadBytes();
        var table = SkaCompressTable.TryLoad(entry.RotationTable.ReadBytes(), entry.TranslationTable.ReadBytes())
            ?? throw new InvalidDataException("The Project 8 character requires its original animation lookup tables.");
        var action = SkaNextGenParser.Parse(bytes, table);
        if (map.MappedBoneCount != map.SourceBoneCount || action.Version != 0x28 ||
            action.BoneTracks.Length != map.SourceBoneCount || !float.IsFinite(action.Duration) || action.Duration <= 0)
        {
            throw new InvalidDataException("The selected model's default animation does not bind to its physical rig.");
        }

        // Use the same strict skin, paired VRAM, materials and QbKey track binding as the explicit SKA export.
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = entry.Skin,
            FileName = Path.GetFileName(entry.Skin.EntryName),
            OutputStem = entry.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = target.Skeleton,
            PreparedSkeletonSourceName = entry.Skeleton.EntryName,
            PreparedSkeletonIsExactLaterPs3 = target.IsExactLaterPs3,
            SkaSourceSkeletonSourceName = entry.AnimationSkeleton.EntryName,
            SkaSourceSkeletonIsExactLaterPs3 = source.IsExactLaterPs3,
            SkaQbKeyBoneMap = map,
            SkaAnimations = [(entry.IdleName, action)],
            CancellationToken = token
        });
        if (document.NativeSource is not XbxSceneNativeSource { Scene.NativeSkinProfile: XbxNativeSkinProfile.LaterPs3 } native ||
            document.Skeletons is not [var rig] || !IsHumanHeadRig(rig) || document.Meshes.Count == 0 ||
            document.Animations is not [{ Channels.Count: > 0 }])
        {
            throw new InvalidDataException("The selected PS3 character has no complete weighted rig and default action.");
        }
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.Primitives.Count == 0 || mesh.Primitives.Any(primitive => primitive.Skin?.SkeletonIndex != 0 ||
                !P8Ps3SkinSceneAdapter.HasOriginalDiffuse(document, native, primitive.MaterialIndex)))
            {
                throw new InvalidDataException("A selected PS3 character draw lacks its source skin or diffuse texture.");
            }
        }

        var scale = entry.Scale;
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z) ||
            scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
        {
            throw new InvalidDataException("The selected PS3 appearance has an invalid character scale.");
        }
        if (scale != Vector3.One)
        {
            var scaled = new ModelSkeleton
            {
                Name = rig.Name,
                BindMode = rig.BindMode,
                RootTransform = rig.RootTransform * Matrix4x4.CreateScale(scale)
            };
            scaled.Bones.AddRange(rig.Bones);
            document.Skeletons[0] = scaled;
        }
        document.NativeMetadata.Add(new P8Ps3SkaterMetadata(entry.Id, entry.IdleName, action.Duration));
        token.ThrowIfCancellationRequested();
        return document;
    }

    internal static bool IsHumanHeadRig(ModelSkeleton rig) =>
        rig.Bones.Count > HeadJoint && rig.Bones[HeadJoint].NativeChecksum == 0xDDEC28AF;
}

internal sealed record P8Ps3SkaterMetadata(string Id, string IdleName, float IdleDurationSeconds)
    : NativeRenderMetadata("p8_ps3_skater");
