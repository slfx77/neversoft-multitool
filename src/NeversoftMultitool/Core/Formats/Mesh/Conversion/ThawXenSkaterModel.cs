// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds the selected Xbox 360 outfit on its original shop rig and standing action.</summary>
internal static class ThawXenSkaterModel
{
    internal const int HeadJoint = 30;

    internal static ModelDocument Build(ThawXenSkaterCatalog.Entry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        var bytes = entry.Skeleton.ReadBytes();
        if (!ThawSkeletonFile.IsExactBigEndianThawSkeleton(bytes))
        {
            throw new InvalidDataException("The Xbox 360 shop requires its original big-endian THPS7 skeleton.");
        }
        var rig = ThawSkeletonFile.Parse(bytes);
        if (rig.Bones.Length != 52 || rig.Bones[HeadJoint].NameChecksum != Key.HashLower("bone_head"))
        {
            throw new InvalidDataException("The shop skeleton does not contain the original human joint palette.");
        }
        var table = SkaCompressTable.TryLoad(entry.RotationTablePath, entry.TranslationTablePath)
            ?? throw new InvalidDataException("The original skater animation compression tables are unavailable.");
        var idle = SkaFile.Parse(entry.Idle.ReadBytes(), table);
        if (idle.BoneTracks.Length != rig.Bones.Length || !float.IsFinite(idle.Duration) || idle.Duration <= 0)
        {
            throw new InvalidDataException("The shop action does not address the selected human rig.");
        }

        var document = new ModelDocument { Name = entry.DisplayName, SourceKind = ModelSourceKind.XbxScene };
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(entry.Scale)));
        foreach (var part in entry.Parts)
        {
            token.ThrowIfCancellationRequested();
            var scene = NextGenSceneFile.ParseThawXenSkin(Path.GetFileName(part.SkinPath), File.ReadAllBytes(part.SkinPath));
            var textures = ReadTextures(part, token);
            XbxGeometryWriter.AppendExplicitSkinPart(document, scene, MeshCompanionResolver.CreateXbxTextureResolver(textures),
                part.Slot + "__", 0, rig, null, token);
        }
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(entry.IdleName, idle)]);
        if (document.Animations is not [{ Channels.Count: > 0 }])
        {
            throw new InvalidDataException("The original skateshop action produced no bound channels.");
        }
        document.NativeMetadata.Add(new ThawXenSkaterMetadata(entry.Id, entry.IdleName, idle.Duration));
        token.ThrowIfCancellationRequested();
        return document;
    }

    private static Dictionary<uint, Ps2Texture> ReadTextures(ThawXenSkaterCatalog.Part part, CancellationToken token)
    {
        var bytes = File.ReadAllBytes(part.TexturePath);
        if (!NextGenTexFile.TryProbe(bytes, out var isPs3, out _) || isPs3)
        {
            throw new InvalidDataException($"'{part.TexturePath}' is not an Xbox 360 texture dictionary.");
        }
        var decoded = NextGenTexFile.Parse(bytes, null);
        var textures = new Dictionary<uint, Ps2Texture>();
        if (!decoded.Success || decoded.Textures.Count == 0)
        {
            throw new InvalidDataException($"'{part.TexturePath}': {decoded.ErrorMessage}");
        }
        foreach (var texture in decoded.Textures)
        {
            token.ThrowIfCancellationRequested();
            if (texture.Pixels is null || !textures.TryAdd(texture.Checksum, texture))
            {
                throw new InvalidDataException($"'{part.TexturePath}' contains missing or ambiguous textures.");
            }
        }
        foreach (var swap in part.Artwork)
        {
            token.ThrowIfCancellationRequested();
            var key = Key.HashLower(swap.Replace);
            var image = XenImgFile.Parse(File.ReadAllBytes(swap.ImagePath));
            if (!textures.ContainsKey(key) || !image.Success || image.Textures is not [{ Pixels: not null } replacement])
            {
                throw new InvalidDataException($"'{swap.ImagePath}' cannot replace '{swap.Replace}' in the selected board.");
            }
            textures[key] = replacement;
        }
        return textures;
    }
}

internal sealed record ThawXenSkaterMetadata(string Id, string IdleName, float IdleDurationSeconds)
    : NativeRenderMetadata("thaw_xen_skater");
