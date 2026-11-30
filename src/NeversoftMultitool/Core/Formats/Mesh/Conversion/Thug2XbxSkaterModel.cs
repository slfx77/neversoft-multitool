// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds the declared stock THUG2 outfit and shop idle on one source-owned V2 rig.</summary>
internal static class Thug2XbxSkaterModel
{
    internal const string BodyPrefix = "body__";
    internal const string BoardPrefix = "board__";

    /// <summary>Reads detached original inputs and publishes a complete weighted model only after preparation succeeds.</summary>
    /// <remarks>The board remains in this export document; frontend presentation may hide its named draws.</remarks>
    internal static ModelDocument Build(Thug2XbxSkaterCatalog catalog, Thug2XbxSkaterRoster.Profile profile,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(profile);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(catalog.FindFixedSkater(profile.Id), profile))
        {
            throw new ArgumentException("The profile must be a fixed named skater in the selected THUG2 catalog.", nameof(profile));
        }
        var recipe = catalog.ReadScripts(read => Thug2XbxSkaterRecipe.Read(read, profile, token), token)
            ?? throw new InvalidDataException("The selected THUG2 appearance owner is unavailable.");
        var body = recipe.Parts.Single(part => part.Slot is "body" or "ped_body");
        var board = recipe.Parts.Single(part => part.Slot == "board");
        var inputs = Thug2XbxSkaterAssets.Read(catalog, body.Mesh, board.Mesh, recipe.Deck?.Image, recipe.Grip?.Image, token);
        var rig = SkeletonAssetLoader.Parse(inputs.Skeleton.Path, inputs.Skeleton.Bytes);
        if (rig is not { Version: 2, Bones.Length: > 0 })
        {
            throw new InvalidDataException("The THUG2 shop requires its original V2 skeleton.");
        }
        var idle = Thug2XbxSkinAnimation.ReadClip(inputs.Idle.Path, inputs.Idle.Bytes, inputs.Table);
        if (idle.BoneTracks.Length != rig.Bones.Length || !float.IsFinite(idle.Duration) || idle.Duration <= 0
            || !idle.BoneTracks.Any(track => track.RotationKeys.Length > 0 || track.TranslationKeys.Length > 0))
        {
            throw new InvalidDataException("The original shop action does not address the selected rig.");
        }
        ValidateRemoval(inputs, token);
        var bodyScene = ReadSkin(inputs.Body.Skin, token);
        var boardScene = ReadSkin(inputs.Board.Skin, token);
        var bodyTextures = Thug2XbxSkaterArtwork.Read(bodyScene, inputs.Body.Texture, token);
        var boardTextures = Thug2XbxSkaterArtwork.Read(boardScene, inputs.Board.Texture, token);
        // master_editable_list runs the griptape replacement before deck_graphic.
        Thug2XbxSkaterArtwork.Replace(boardTextures, recipe.Grip, inputs.Grip, token);
        Thug2XbxSkaterArtwork.Replace(boardTextures, recipe.Deck, inputs.Deck, token);

        var document = new ModelDocument { Name = profile.DisplayName, SourceKind = ModelSourceKind.XbxScene };
        var modelRig = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(recipe.Scale.ObjectScale));
        document.Skeletons.Add(modelRig);
        var inverseBinds = recipe.Scale.BuildInverseBinds(modelRig);
        foreach (var part in recipe.Parts)
        {
            token.ThrowIfCancellationRequested();
            var isBoard = part.Slot == "board";
            var scene = isBoard ? boardScene : bodyScene;
            var textures = isBoard ? boardTextures : bodyTextures;
            XbxGeometryWriter.AppendExplicitSkinPart(document, scene,
                MeshCompanionResolver.CreateXbxTextureResolver(textures), isBoard ? BoardPrefix : BodyPrefix,
                0, rig, inverseBinds, token);
        }
        var shopIdle = Thug2XbxShopPose.Apply(idle, rig, profile.Stance.Key, token);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(inputs.IdleName, shopIdle)], preserveConstantChannels: true);
        if (document.Animations is not [var animation] || !animation.Channels.Any(channel => channel.KeyCount > 0))
        {
            throw new InvalidDataException("The original THUG2 shop action produced no bound animation channels.");
        }
        document.NativeMetadata.Add(new Thug2XbxSkaterMetadata(profile.Id, inputs.IdleName, idle.Duration));
        token.ThrowIfCancellationRequested();
        return document;
    }

    private static ParsedScene ReadSkin(Thug2XbxSkaterAssets.Asset source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (MeshTypeDetector.DetectFromBytes(source.Path, source.Bytes, source.Bytes.LongLength)
            is not { Kind: MeshFileKind.XbxScene, DisplayFormat: "Xbox Scene" })
        {
            throw new InvalidDataException($"'{source.Source}' is not a native Xbox/Windows skinned scene.");
        }
        var scene = XbxSceneFile.Parse(source.Bytes);
        token.ThrowIfCancellationRequested();
        return scene;
    }

    private static void ValidateRemoval(Thug2XbxSkaterAssets.Inputs inputs, CancellationToken token)
    {
        var sidecars = new List<CasPolyRemovalDocument>(2);
        foreach (var part in new[] { inputs.Body, inputs.Board })
        {
            token.ThrowIfCancellationRequested();
            if (part.Cas is { } source)
            {
                sidecars.Add(CasPolyRemovalFile.Parse(source.Bytes, CasPolyRemovalPlatform.Xbox));
            }
        }
        uint mask = 0;
        foreach (var sidecar in sidecars)
        {
            mask |= sidecar.RemovalMask;
        }
        foreach (var sidecar in sidecars)
        {
            foreach (var entry in sidecar.Entries)
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Mask & mask) != 0)
                {
                    throw new InvalidDataException("This THUG2 outfit requires active CAS triangle removal that is not yet bound to its native mesh order.");
                }
            }
        }
    }
}

/// <summary>The selected profile and its repeating shop action; board draws retain the <c>board__</c> prefix.</summary>
internal sealed record Thug2XbxSkaterMetadata(string Id, string IdleName, float IdleDurationSeconds, bool IsRemixPsp = false)
    : NativeRenderMetadata(IsRemixPsp ? "thug2_remix_psp_skater" : "thug2_xbx_skater");
