// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the original Remix GE outfit on the Human rig and the selected shop action.</summary>
internal static class PspRemixSkaterModel
{
    internal static ModelDocument Build(PspRemixSkaterPortraits.Actor actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selection = actor.Model ?? throw new InvalidDataException($"No supported Remix outfit for '{actor.Name}'.");
        if (Directory.Exists(selection.Owner))
        {
            return Compose(new PspRemixParkSources(selection.Owner), selection, token);
        }
        var archive = ArchiveAssetBackend.TryOpen(selection.Owner)
            ?? throw new InvalidDataException("The selected Remix disc could not be reopened.");
        using (archive.FileSystem)
        {
            if (!PspRemixParkSources.IsDisc(archive))
            {
                throw new InvalidDataException("Invalid Remix disc.");
            }
            return Compose(new PspRemixParkSources(archive), selection, token);
        }
    }

    private static ModelDocument Compose(PspRemixParkSources sources, PspRemixSkaterSelection selected,
        CancellationToken token)
    {
        // A gallery row can survive a source-file update. Re-read its declarations from the same original owner.
        var current = PspRemixSkaterSelection.Reader(sources, selected.Owner, token)(selected.Profile)
            ?? throw new InvalidDataException("The selected Remix appearance is no longer available.");
        var (_, profile, outfit, motion) = current;
        var rigPath = PspRemixSkaterSelection.NativePath(motion.RigPath, "skeletons/", ".ske", ".ps2");
        var clipPath = PspRemixSkaterSelection.NativePath(motion.ClipPath, "anims/", ".ska", ".ps2");
        var rig = SkeletonAssetLoader.Parse(rigPath, Read(rigPath));
        var animation = SkaFile.ParseLegacyExact(Read(clipPath), PspRemixSkaterSelection.ReadTable(sources, token));
        if (rig is not { Version: 2, Bones.Length: > 0 } || animation.BoneTracks.Length != rig.Bones.Length ||
            !SkaCompressedParser.IsThug2LooseFamily(animation.Version, animation.Flags) ||
            !float.IsFinite(animation.Duration) || animation.Duration <= 0)
        {
            throw new InvalidDataException("The authored Remix shop animation does not address its original rig.");
        }

        var document = new ModelDocument
        {
            Name = profile.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            PreserveVertexNormals = true
        };
        var modelRig = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(outfit.Scale.ObjectScale));
        document.Skeletons.Add(modelRig);
        var binds = outfit.Scale.BuildInverseBinds(modelRig);
        var sidecars = new List<CasPolyRemovalDocument>();
        foreach (var part in outfit.Parts)
        {
            var skinPath = PspRemixSkaterSelection.NativePath(part.Mesh, "models/", ".skin", ".psp");
            var source = Read(skinPath);
            var casPath = PspRemixSkaterSelection.CasPath(skinPath);
            sidecars.Add(CasPolyRemovalFile.Parse(Read(casPath), CasPolyRemovalPlatform.Ps2));
            var board = part.Slot == "board";
            var mesh = board ? PspRemixSkaterBoardArt.Read(source, outfit, Read, token) : PspGeMeshFile.Parse(source);
            if (!PspCutSkinRigResolver.HasCompleteCompatibleJointRange(mesh, rig.Bones.Length))
            {
                throw new InvalidDataException($"'{skinPath}' has a GE bone palette outside the declared shop rig.");
            }
            var firstTexture = document.Textures.Count;
            var firstMaterial = document.Materials.Count;
            var prefix = part.Slot switch
            {
                "board" => Thug2XbxSkaterModel.BoardPrefix,
                "body" or "ped_body" => Thug2XbxSkaterModel.BodyPrefix,
                _ => Thug2XbxSkaterModel.BodyPrefix + part.Slot + "__"
            };
            XbxGeometryWriter.AppendExplicitSkinPart(document, mesh.Scene, mesh.ResolveTexture,
                prefix, 0, rig, binds, token);
            RecordAuthoredNormals(document, mesh, firstMaterial, token);
            PspGeMipChainExport.Attach(document, mesh, firstTexture);
        }
        var removal = sidecars.Aggregate(0u, (mask, cas) => mask | cas.RemovalMask);
        if (sidecars.Any(cas => cas.Entries.Any(entry => (entry.Mask & removal) != 0)))
        {
            throw new InvalidDataException("This Remix outfit requires active CAS polygon removal on its GE parts.");
        }
        var idle = Thug2XbxShopPose.Apply(animation, rig, profile.Stance.Key, token);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(motion.ClipName, idle)], preserveConstantChannels: true);
        if (document.Animations is not [var action] || !action.Channels.Any(channel => channel.KeyCount > 0))
        {
            throw new InvalidDataException("The original Remix action contains no bound channels.");
        }
        document.NativeMetadata.Add(new Thug2XbxSkaterMetadata(profile.Id, motion.ClipName, animation.Duration, IsRemixPsp: true));
        return document;

        byte[] Read(string path) => PspRemixSkaterSelection.ReadAsset(sources, path, token);
    }

    private static void RecordAuthoredNormals(ModelDocument document, PspGeMeshFile mesh, int firstMaterial,
        CancellationToken token)
    {
        var authored = mesh.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .GroupBy(draw => draw.MaterialChecksum)
            .Where(group => group.All(draw => draw.Vertices.All(HasAuthoredNormal)))
            .Select(group => group.Key)
            .ToHashSet();
        for (var index = firstMaterial; index < document.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var metadata = document.Materials[index].NativeMetadata;
            if (metadata is [PspGeMaterialRenderMetadata state] && authored.Contains(state.Checksum))
            {
                metadata[0] = state with { HasAuthoredNormals = true };
            }
        }
    }

    private static bool HasAuthoredNormal(XbxVertex vertex) =>
        vertex.HasNormal && vertex.Normal.LengthSquared() is > .000001f and < float.PositiveInfinity;
}
