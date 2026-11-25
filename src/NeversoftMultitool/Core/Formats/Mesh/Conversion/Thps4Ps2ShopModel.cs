// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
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
        var neutral = ReadClip(assets.DefaultPose, tables, hierarchy.Bones.Length);
        var rig = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(hierarchy, neutral);
        var action = ReadClip(assets.Idle, tables, hierarchy.Bones.Length);
        var document = new ModelDocument
        {
            Name = entry.DisplayName,
            SourceKind = ModelSourceKind.Ps2Scene,
            PreserveVertexNormals = true
        };
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig));
        var bodyCas = CasPolyRemovalFile.Parse(assets.BodyCas.Bytes, CasPolyRemovalPlatform.Ps2);
        var boardCas = CasPolyRemovalFile.Parse(assets.BoardCas.Bytes, CasPolyRemovalPlatform.Ps2);
        var visibility = new Thps4Ps2ShopVisibility(bodyCas, boardCas);
        Thps4Ps2ShopSkin.Append(document, "body", rig.Bones.Length, assets.BodySkin, assets.BodyTextures,
            visibility, bodyCas, null, null, token);
        Thps4Ps2ShopSkin.Append(document, "board", rig.Bones.Length, assets.BoardSkin, assets.BoardTextures,
            visibility, boardCas, assets.Deck, assets.Grip, token);
        var shopPose = Thps4ShopPose.Apply(action, rig, entry.Flipped);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(entry.IdleName, shopPose)], preserveConstantChannels: true);
        if (document.Animations.Count != 1)
        {
            throw new InvalidDataException("The selected PS2 shop action supplied no usable animation.");
        }
        document.NativeMetadata.Add(new Thps4Ps2ShopMetadata(entry.Id, entry.IdleName, action.Duration));
        token.ThrowIfCancellationRequested();
        return document;
    }

    private static SkaAnimation ReadClip(Thps4Ps2ShopCatalog.Asset asset, SkaCompressTable tables, int boneCount)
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
        if (!float.IsFinite(clip.Duration) || clip.Duration <= 0 || clip.BoneTracks.Length != boneCount ||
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
