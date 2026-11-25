// SPDX-License-Identifier: 0BSD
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
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig));
        AppendPart(document, entry.BodyPath, entry.BodyTexturePath, "body__", null, token);
        AppendPart(document, entry.BoardPath, entry.BoardTexturePath, "board__", entry, token);
        token.ThrowIfCancellationRequested();
        Thps4PcSkinAnimation.Attach(document, (entry.IdleName, idle));
        document.NativeMetadata.Add(new Thps4PcSkaterMetadata(entry.Id, Path.GetFileName(entry.BodyPath),
            Path.GetFileName(entry.BoardPath), Path.GetFileName(entry.SkeletonPath), Path.GetFileName(entry.DefaultPosePath),
            entry.IdleName, Path.GetFileName(entry.IdlePath), idle.Duration, Path.GetFileName(entry.DeckImagePath),
            entry.DeckTextureChecksum));
        return document;
    }

    private static SkaAnimation ReadCharacterAnimation(string path, SkaCompressTable table, int boneCount)
    {
        var animation = Thps4PcDatAnimationFile.ParseExact(File.ReadAllBytes(path), table);
        if (!animation.IsThps4PcCharacterAnimation || animation.BoneTracks.Length != boneCount ||
            !animation.BoneTracks.Any(track => track.RotationKeys.Length > 0 || track.TranslationKeys.Length > 0))
            throw new InvalidDataException($"'{Path.GetFileName(path)}' does not address the supplied Windows character rig.");
        return animation;
    }

    private static void AppendPart(ModelDocument document, string skinPath, string texturePath,
        string prefix, Thps4PcSkaterCatalog.Entry? deck, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene = Thps4PcDatSceneFile.Parse(skinPath);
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

        if (deck != null)
        {
            if (!used.Contains(deck.DeckTextureChecksum))
                throw new InvalidDataException($"The selected board does not use deck texture 0x{deck.DeckTextureChecksum:X8}.");
            var replacement = Thps4PcDatImageFile.Parse(File.ReadAllBytes(deck.DeckImagePath));
            if (!replacement.Success || replacement.Textures is not [{ Pixels: not null } image])
                throw new InvalidDataException($"'{Path.GetFileName(deck.DeckImagePath)}' has no usable deck image. {replacement.ErrorMessage}");

            // The game replaces one texture binding. The board still uses the same material,
            // UVs, sampler and pass state, including when another part reuses that checksum.
            textures[deck.DeckTextureChecksum] = image;
        }
        var provider = MeshCompanionResolver.CreateXbxTextureResolver(textures);
        XbxGeometryWriter.AppendThps4PcSkaterPart(document, scene, provider, prefix, token);
    }
}
