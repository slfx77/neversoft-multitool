// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds the original PS2 shop character, equipped board and selected action on their common human rig.</summary>
internal static class Thps4Ps2ShopModel
{
    internal static ModelDocument Build(Thps4Ps2ShopCatalog catalog, Thps4Ps2ShopCatalog.Entry entry,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var assets = catalog.ReadInputs(entry, token);
        var tables = SkaCompressTable.TryLoad(assets.RotationTable.Bytes, assets.TranslationTable.Bytes)
            ?? throw new InvalidDataException("Invalid THPS4 PS2 character key tables.");
        var hierarchy = SkeletonAssetLoader.Parse(assets.Skeleton.Path, assets.Skeleton.Bytes);
        if (hierarchy.Version != 1 || hierarchy.Bones.Length != 50)
        {
            throw new InvalidDataException("The THPS4 PS2 shop appearance needs its 50-joint human hierarchy.");
        }

        // This .ske contains only names, parents and mirror partners. The original animload_human
        // registers the neutral pose separately; keep its local translations in original game units.
        var neutral = ReadClip(assets.DefaultPose, tables, hierarchy.Bones.Length, isDefaultPose: true);
        var rig = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(hierarchy, neutral);
        var action = ReadClip(assets.Idle, tables, hierarchy.Bones.Length);
        var document = new ModelDocument
        {
            Name = entry.DisplayName,
            SourceKind = ModelSourceKind.Ps2Scene,
            PreserveVertexNormals = true
        };
        var human = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(assets.BodyShape?.ObjectScale ?? 1f));
        document.Skeletons.Add(human);
        // SLUS_205.04 scales the completed joint basis at 0x12032C before multiplying by its inverse neutral.
        // All equipped parts use the same 50-entry palette. Their editable neutral transforms and clips stay intact.
        var inverseBinds = Thps4PcSkaterModel.BuildBodyShapeBinds(human, assets.BodyShape);
        var sidecars = new CasPolyRemovalDocument[assets.Parts.Count];
        for (var i = 0; i < sidecars.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            sidecars[i] = CasPolyRemovalFile.Parse(assets.Parts[i].Cas.Bytes, CasPolyRemovalPlatform.Ps2);
        }
        var visibility = new Thps4Ps2ShopVisibility(sidecars);
        for (var i = 0; i < sidecars.Length; i++)
        {
            Thps4Ps2ShopSkin.Append(document, assets.Parts[i], 0, visibility, sidecars[i], inverseBinds, token);
        }
        if (document.TriangleCount == 0)
        {
            throw new InvalidDataException("The selected PS2 outfit has no visible skinned geometry.");
        }
        var shopPose = Thps4ShopPose.Apply(action, rig, entry.Flipped);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(entry.IdleName, shopPose)], preserveConstantChannels: true);
        if (document.Animations.Count != 1)
        {
            throw new InvalidDataException("The selected PS2 shop action supplied no usable animation.");
        }
        if (assets.Prop is { } prop)
        {
            Thps4Ps2ShopPropModel.Append(document, prop, tables, action.Duration, token);
        }
        document.NativeMetadata.Add(new Thps4Ps2ShopMetadata(entry.Id, entry.IdleName, action.Duration));
        token.ThrowIfCancellationRequested();
        return document;
    }

    internal static SkaAnimation ReadClip(Thps4Ps2ShopCatalog.Asset asset, SkaCompressTable tables, int boneCount,
        bool isDefaultPose = false)
    {
        // Both original PS2 V1 character streams use 0x06800000 (compressed, indexed local Q/T).
        var bytes = asset.Bytes;
        if (bytes.Length < 28 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x06800000 ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12)) != boneCount)
        {
            throw new InvalidDataException($"'{asset.Path}' is not the indexed PS2 character action for this rig.");
        }
        var clip = SkaFile.ParseLegacyExact(bytes, tables);
        if (!float.IsFinite(clip.Duration) || clip.Duration < 0 || (clip.Duration == 0 && !isDefaultPose) ||
            clip.BoneTracks.Length != boneCount ||
            clip.BoneTracks.Where((track, i) => track.BoneIndex != i || track.RotationKeys.Length == 0 ||
                track.TranslationKeys.Length == 0).Any())
        {
            throw new InvalidDataException($"'{asset.Path}' does not supply a complete native character pose.");
        }
        return clip;
    }
}

/// <summary>The original named shop entry and its selected PS2 action.</summary>
internal sealed record Thps4Ps2ShopMetadata(string Id, string IdleName, float IdleDurationSeconds)
    : NativeRenderMetadata("thps4_ps2_skater");
