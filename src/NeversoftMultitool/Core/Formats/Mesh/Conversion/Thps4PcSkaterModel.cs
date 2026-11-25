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
    internal static ModelDocument Load(Thps4PcSkaterCatalog.Entry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var table = SkaCompressTable.TryLoad(entry.RotationTablePath, entry.TranslationTablePath)
            ?? throw new InvalidDataException("The THPS4 Windows character compression tables could not be read.");
        var skeleton = SkeletonAssetLoader.Parse(entry.SkeletonPath, File.ReadAllBytes(entry.SkeletonPath));
        var defaultPose = ReadCharacterAnimation(entry.DefaultPosePath, table, skeleton.Bones.Length);
        var rig = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, defaultPose);
        if (!rig.HasThps4PcDefaultPose)
            throw new InvalidDataException("The THPS4 Windows shop appearance requires its V1 character rig and default pose.");
        var idle = ReadCharacterAnimation(entry.IdlePath, table, rig.Bones.Length);

        var document = new ModelDocument { Name = entry.DisplayName, SourceKind = ModelSourceKind.XbxScene };
        var shopRig = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(entry.BodyShape?.ObjectScale ?? 1f));
        document.Skeletons.Add(shopRig);
        var inverseBinds = BuildBodyShapeBinds(shopRig, entry.BodyShape);
        var clothing = new Dictionary<string, string>();
        foreach (var part in entry.Parts)
        {
            var slot = part.Slot switch
            {
                "skater_f_torso" => "torso",
                "skater_f_legs" => "legs",
                _ => part.Slot
            };
            AppendPart(document, entry, part, slot + "__", inverseBinds, token);
            if (slot is not ("body" or "board"))
                clothing.Add(slot, Path.GetFileName(part.SkinPath));
        }
        token.ThrowIfCancellationRequested();
        Thps4PcSkinAnimation.Attach(document, (entry.IdleName, idle));
        document.NativeMetadata.Add(new Thps4PcSkaterMetadata(entry.Id, Path.GetFileName(entry.BodyPath),
            Path.GetFileName(entry.BoardPath), Path.GetFileName(entry.SkeletonPath), Path.GetFileName(entry.DefaultPosePath),
            entry.IdleName, Path.GetFileName(entry.IdlePath), idle.Duration, Path.GetFileName(entry.DeckImagePath),
            entry.DeckTextureChecksum, Path.GetFileName(entry.GriptapeImagePath), entry.GriptapeTextureChecksum,
            clothing));
        return document;
    }

    private static Matrix4x4[]? BuildBodyShapeBinds(ModelSkeleton skeleton, Thps4PcSkaterBodyShape? shape)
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

    private static void AppendPart(ModelDocument document, Thps4PcSkaterCatalog.Entry entry,
        Thps4PcSkaterCatalog.Part part, string prefix, Matrix4x4[]? inverseBinds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene = Thps4PcDatSceneFile.Parse(part.SkinPath, entry.CasOutfit, part.CasPath, token);
        var texturePath = part.TexturePath;
        var dictionary = Thps4PcDatTextureFile.Parse(texturePath);
        if (!dictionary.Success)
            throw new InvalidDataException($"'{Path.GetFileName(texturePath)}': {dictionary.ErrorMessage}");
        var textures = new Dictionary<uint, Ps2Texture>(dictionary.Textures.Count);
        foreach (var texture in dictionary.Textures)
        {
            if (!textures.TryAdd(texture.Checksum, texture))
                throw new InvalidDataException($"'{Path.GetFileName(texturePath)}' repeats texture 0x{texture.Checksum:X8}.");
        }
        var used = scene.Materials.SelectMany(material => material.Passes)
            .Select(pass => pass.TextureChecksum).Where(checksum => checksum != 0).ToHashSet();
        foreach (var checksum in used)
        {
            if (!textures.ContainsKey(checksum))
                throw new InvalidDataException($"'{Path.GetFileName(texturePath)}' is missing texture 0x{checksum:X8}.");
        }
        if (part.Slot == "board")
        {
            if (entry.DeckImagePath is { } deckPath && entry.DeckTextureChecksum is { } deckChecksum)
                ReplaceBoardImage(textures, used, deckChecksum, deckPath);
            if (entry.GriptapeImagePath is { } gripPath && entry.GriptapeTextureChecksum is { } gripChecksum)
                ReplaceBoardImage(textures, used, gripChecksum, gripPath);
        }
        var provider = MeshCompanionResolver.CreateXbxTextureResolver(textures);
        XbxGeometryWriter.AppendThps4PcSkaterPart(document, scene, provider, prefix, inverseBinds, token);
    }

    private static void ReplaceBoardImage(Dictionary<uint, Ps2Texture> textures, HashSet<uint> used,
        uint checksum, string imagePath)
    {
        if (!used.Contains(checksum))
            throw new InvalidDataException($"The selected board does not use texture 0x{checksum:X8}.");
        var replacement = Thps4PcDatImageFile.Parse(File.ReadAllBytes(imagePath));
        if (!replacement.Success || replacement.Textures is not [{ Pixels: not null } image])
            throw new InvalidDataException($"'{Path.GetFileName(imagePath)}' has no usable board image. {replacement.ErrorMessage}");
        // Keep the native pass, material and sampling state; only its bound artwork changes.
        textures[checksum] = image;
    }
}
