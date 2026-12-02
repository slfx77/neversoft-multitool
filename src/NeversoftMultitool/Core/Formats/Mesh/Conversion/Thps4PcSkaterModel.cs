// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Loads a THPS4 Windows shop appearance directly into the weighted model used for preview and export.</summary>
internal static class Thps4PcSkaterModel
{
    internal static ModelDocument Load(Thps4PcSkaterCatalog.Entry entry, CancellationToken token, string? shopClip = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var selection = shopClip is null ? null : entry.FindShopClip(shopClip)
            ?? throw new InvalidDataException($"'{shopClip}' is not an independently selectable shop clip for '{entry.Id}'.");
        var clipPath = selection?.Path ?? entry.IdlePath;
        var clipName = selection?.Name ?? entry.IdleName;
        var flipped = selection?.Flipped ?? entry.Flipped;
        var table = SkaCompressTable.TryLoad(entry.RotationTablePath, entry.TranslationTablePath)
            ?? throw new InvalidDataException("The THPS4 Windows character compression tables could not be read.");
        var rig = ReadRig(entry.SkeletonPath, entry.DefaultPosePath, table);
        var clip = ReadCharacterAnimation(clipPath, table, rig.Bones.Length);

        var document = new ModelDocument { Name = entry.DisplayName, SourceKind = ModelSourceKind.XbxScene };
        var shopRig = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(entry.BodyShape?.ObjectScale ?? 1f));
        document.Skeletons.Add(shopRig);
        var inverseBinds = BuildBodyShapeBinds(shopRig, entry.BodyShape);
        var clothing = new Dictionary<string, string>();
        foreach (var part in entry.Parts)
        {
            var slot = part.Slot switch
            {
                "skater_m_head" or "skater_f_head" => "head",
                "skater_m_torso" or "skater_f_torso" => "torso",
                "skater_m_legs" or "skater_f_legs" => "legs",
                _ => part.Slot
            };
            AppendPart(document, part, entry.CasOutfit, entry.Artwork, slot + "__", 0, inverseBinds, token);
            if (slot is not ("body" or "board"))
            {
                clothing.Add(slot, Path.GetFileName(part.SkinPath));
            }
        }
        token.ThrowIfCancellationRequested();
        var shopAnimation = Thps4PcShopPose.Apply(clip, rig, flipped);
        Thps4PcSkinAnimation.Attach(document, (clipName, shopAnimation));
        if (entry.Prop is { } prop)
        {
            AppendProp(document, prop, table, shopAnimation.Duration, token);
        }

        document.NativeMetadata.Add(new Thps4PcSkaterMetadata(entry.Id, Path.GetFileName(entry.BodyPath),
            Path.GetFileName(entry.BoardPath), Path.GetFileName(entry.SkeletonPath), Path.GetFileName(entry.DefaultPosePath),
            clipName, Path.GetFileName(clipPath), clip.Duration, Path.GetFileName(entry.DeckImagePath),
            entry.DeckTextureChecksum, Path.GetFileName(entry.GriptapeImagePath), entry.GriptapeTextureChecksum,
            clothing, entry.Artwork.Select(swap => new Thps4PcSkaterTextureMetadata(swap.Slot,
                swap.ReplaceTexture, swap.RelativeImagePath, swap.TextureChecksum)).ToArray(), flipped));
        return document;
    }

    private static Ps2Skeleton ReadRig(string skeletonPath, string defaultPosePath, SkaCompressTable table)
    {
        var skeleton = SkeletonAssetLoader.Parse(skeletonPath, File.ReadAllBytes(skeletonPath));
        var defaultPose = ReadCharacterAnimation(defaultPosePath, table, skeleton.Bones.Length);
        var rig = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, defaultPose);
        if (!rig.HasThps4PcDefaultPose)
        {
            throw new InvalidDataException($"'{Path.GetFileName(skeletonPath)}' requires its V1 Windows default pose.");
        }
        return rig;
    }

    private static void AppendProp(ModelDocument document, Thps4PcShopPropRecipe prop, SkaCompressTable table,
        float shopDuration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rig = ReadRig(prop.SkeletonPath, prop.DefaultPosePath, table);
        var idle = ReadCharacterAnimation(prop.IdlePath, table, rig.Bones.Length);
        var skeletonIndex = document.Skeletons.Count;
        // The item entity shares the actor's origin, while its bind, stance, scale and pose are independent.
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, name: prop.Name));
        Thps4ShopPose.AttachSynchronizedProp(document, skeletonIndex, Thps4PcShopPose.Apply(idle, rig, prop.Flipped),
            prop.IdleName, shopDuration);
        var part = new Thps4PcSkaterCatalog.Part(prop.Name, prop.SkinPath, prop.TexturePath, prop.CasPath);
        var cas = Thps4PcCasOutfit.Read([prop.CasPath], token);
        AppendPart(document, part, cas, [], prop.Name + "__", skeletonIndex, null, token);
    }

    internal static Matrix4x4[]? BuildBodyShapeBinds(ModelSkeleton skeleton, Thps4PcSkaterBodyShape? shape)
    {
        if (shape == null) return null;
        // The game evaluates the complete hierarchy before scaling each joint's basis rows.
        // Incorporating that scale after the original inverse bind keeps every child's animated
        // transform independent of its parent's body shape, including on vertices with mixed weights.
        return skeleton.Bones.Select(bone => shape.BoneScales.TryGetValue(bone.NativeChecksum, out var scale)
            ? bone.InverseBindMatrix * Matrix4x4.CreateScale(scale)
            : bone.InverseBindMatrix).ToArray();
    }

    private static SkaAnimation ReadCharacterAnimation(string path, SkaCompressTable table, int boneCount)
    {
        var animation = Thps4PcDatAnimationFile.ParseExact(File.ReadAllBytes(path), table);
        if (!animation.IsThps4PcCharacterAnimation || animation.BoneTracks.Length != boneCount ||
            !animation.BoneTracks.Any(track => track.RotationKeys.Length > 0 || track.TranslationKeys.Length > 0))
            throw new InvalidDataException($"'{Path.GetFileName(path)}' does not address the supplied Windows character rig.");
        return animation;
    }

    private static void AppendPart(ModelDocument document, Thps4PcSkaterCatalog.Part part, Thps4PcCasOutfit cas,
        IReadOnlyList<Thps4PcSkaterCatalog.Artwork> artwork, string prefix, int skeletonIndex,
        Matrix4x4[]? inverseBinds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene = Thps4PcDatSceneFile.Parse(part.SkinPath, cas, part.CasPath, token);
        var texturePath = part.TexturePath;
        var dictionary = Thps4PcDatTextureFile.Parse(texturePath);
        if (!dictionary.Success)
        {
            throw new InvalidDataException($"'{Path.GetFileName(texturePath)}': {dictionary.ErrorMessage}");
        }

        var textures = new Dictionary<uint, Ps2Texture>(dictionary.Textures.Count);
        foreach (var texture in dictionary.Textures)
        {
            if (!textures.TryAdd(texture.Checksum, texture))
            {
                throw new InvalidDataException($"'{Path.GetFileName(texturePath)}' repeats texture 0x{texture.Checksum:X8}.");
            }
        }
        var used = scene.Materials.SelectMany(material => material.Passes)
            .Select(pass => pass.TextureChecksum).Where(checksum => checksum != 0).ToHashSet();
        foreach (var checksum in used)
        {
            if (!textures.ContainsKey(checksum))
            {
                throw new InvalidDataException($"'{Path.GetFileName(texturePath)}' is missing texture 0x{checksum:X8}.");
            }
        }
        foreach (var swap in artwork)
        {
            if (swap.Slot != part.Slot)
            {
                continue;
            }

            if (!used.Contains(swap.TextureChecksum))
            {
                throw new InvalidDataException($"'{part.Slot}' does not use source texture '{swap.ReplaceTexture}'.");
            }
            // Apply in shop order to this part's dictionary; other slots can reuse the same native checksum.
            textures[swap.TextureChecksum] = Thps4PcSkaterArtwork.ReadImage(swap.ImagePath, token);
        }
        var provider = MeshCompanionResolver.CreateXbxTextureResolver(textures);
        XbxGeometryWriter.AppendThps4PcSkaterPart(document, scene, provider, prefix, skeletonIndex, inverseBinds, token);
    }

}
