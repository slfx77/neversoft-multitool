// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The Project 8 model-viewer body, rig, appearance scale and default action from its owning platform.</summary>
internal static class P8SkaterModel
{
    internal const int HeadJoint = 58;

    internal static ModelDocument Build(P8SkaterCatalog.Entry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var profile = entry.IsXbox360 ? XbxNativeSkinProfile.LaterXen : XbxNativeSkinProfile.LaterPs3;
        var suffix = entry.IsXbox360 ? ".xen" : ".ps3";
        if (!entry.Skin.EntryName.EndsWith(".skin" + suffix, StringComparison.OrdinalIgnoreCase) ||
            !entry.Idle.EntryName.EndsWith(".ska" + suffix, StringComparison.OrdinalIgnoreCase) ||
            !entry.RotationTable.EntryName.EndsWith(".bin" + suffix, StringComparison.OrdinalIgnoreCase) ||
            !entry.TranslationTable.EntryName.EndsWith(".bin" + suffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The selected body, animation and lookup tables require the same Project 8 platform.");
        }
        var target = SkaAnimationSourceRig.Load(entry.Skeleton);
        var source = SkaAnimationSourceRig.Load(entry.AnimationSkeleton);
        var exactRigs = entry.IsXbox360
            ? target.IsExactLaterXen && source.IsExactLaterXen
            : target.IsExactLaterPs3 && source.IsExactLaterPs3;
        if (!exactRigs)
        {
            throw new InvalidDataException("The Project 8 character and its action require their original platform rigs.");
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

        // Share the platform skin loader, native material inputs and exact QbKey track binding with the SKA command.
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = entry.Skin,
            FileName = Path.GetFileName(entry.Skin.EntryName),
            OutputStem = entry.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = target.Skeleton,
            PreparedSkeletonSourceName = entry.Skeleton.EntryName,
            PreparedSkeletonIsExactLaterPs3 = target.IsExactLaterPs3,
            PreparedSkeletonIsExactLaterXen = target.IsExactLaterXen,
            SkaSourceSkeletonSourceName = entry.AnimationSkeleton.EntryName,
            SkaSourceSkeletonIsExactLaterPs3 = source.IsExactLaterPs3,
            SkaSourceSkeletonIsExactLaterXen = source.IsExactLaterXen,
            SkaQbKeyBoneMap = map,
            SkaAnimations = [(entry.IdleName, action)],
            CancellationToken = token
        });
        if (document.NativeSource is not XbxSceneNativeSource native || native.Scene.NativeSkinProfile != profile ||
            document.Skeletons is not [var rig] || !IsHumanHeadRig(rig) || document.Meshes.Count == 0 ||
            document.Animations is not [{ Channels.Count: > 0 }])
        {
            throw new InvalidDataException("The selected Project 8 character has no complete weighted rig and default action.");
        }
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.Primitives.Count == 0 || mesh.Primitives.Any(primitive => primitive.Skin?.SkeletonIndex != 0 ||
                !P8SkinSceneAdapter.HasOriginalDiffuse(document, native, primitive.MaterialIndex)))
            {
                throw new InvalidDataException("A selected Project 8 character draw lacks its source skin or diffuse texture.");
            }
        }

        var scale = entry.Scale;
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z) ||
            scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
        {
            throw new InvalidDataException("The selected Project 8 appearance has an invalid character scale.");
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
        document.NativeMetadata.Add(new P8SkaterMetadata(entry.Id, entry.IdleName, action.Duration, profile));
        token.ThrowIfCancellationRequested();
        return document;
    }

    internal static bool IsHumanHeadRig(ModelSkeleton rig) =>
        rig.Bones.Count > HeadJoint && rig.Bones[HeadJoint].NativeChecksum == 0xDDEC28AF;
}

internal sealed record P8SkaterMetadata(string Id, string IdleName, float IdleDurationSeconds, XbxNativeSkinProfile Profile)
    : NativeRenderMetadata(Profile == XbxNativeSkinProfile.LaterXen ? "p8_xen_skater" : "p8_ps3_skater");
