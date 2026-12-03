// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the source-owned skater body and standing action for a head-and-shoulders portrait.</summary>
internal static class PspProject8SkaterPortraitModel
{
    internal const int HeadJoint = 30;
    internal const int JointCount = 52;

    internal static ModelDocument Build(PspRemixSkaterPortraits.Actor actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = actor.Project8PortraitModel ?? throw new InvalidDataException(
            $"No supported Project 8 PSP portrait for '{actor.Name}'.");
        if (Directory.Exists(selected.Owner))
        {
            return Compose(new PspRemixParkSources(selected.Owner), actor, selected, token);
        }
        var archive = ArchiveAssetBackend.TryOpen(selected.Owner) ?? throw new InvalidDataException(
            "The selected Project 8 PSP disc could not be reopened.");
        using (archive.FileSystem)
        {
            if (!PspRemixParkSources.IsDisc(archive))
            {
                throw new InvalidDataException("Invalid Project 8 PSP disc.");
            }
            return Compose(new PspRemixParkSources(archive), actor, selected, token);
        }
    }

    private static ModelDocument Compose(PspRemixParkSources sources, PspRemixSkaterPortraits.Actor actor,
        PspProject8SkaterSelection selected, CancellationToken token)
    {
        if (PspProject8SkaterSelection.TryRead(sources, selected.Owner, selected.ActorKey, token) != selected)
        {
            throw new InvalidDataException("The selected Project 8 PSP appearance changed before capture.");
        }
        var (rig, idle) = PspProject8SkaterMotion.Read(sources, token);
        var body = sources.FindFile(selected.BodyPath) ?? throw new InvalidDataException(
            $"Missing Project 8 PSP skin '{selected.BodyPath}'.");
        var mesh = PspGeMeshFile.Parse(PspRemixParkSources.ReadSmall(body, token));
        var document = new ModelDocument
        {
            Name = actor.Name,
            SourceKind = ModelSourceKind.XbxScene,
            PreserveVertexNormals = true
        };
        var modelRig = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(selected.ObjectScale));
        if (!IsHumanHeadRig(modelRig))
        {
            throw new InvalidDataException("The Project 8 PSP portrait requires the original human head joint.");
        }
        document.Skeletons.Add(modelRig);
        PspGeSkinPart.Append(document, mesh, selected.BodyPath, Thug2XbxSkaterModel.BodyPrefix, rig, null, token);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(PspProject8SkaterMotion.IdleName, idle)],
            preserveConstantChannels: true);
        if (document.Animations is not [{ Channels.Count: > 0 }])
        {
            throw new InvalidDataException("The Project 8 PSP portrait action contains no bound channels.");
        }
        document.NativeMetadata.Add(new PspProject8SkaterPortraitMetadata(idle.Duration));
        return document;
    }

    internal static bool IsHumanHeadRig(ModelSkeleton rig) =>
        rig.Bones.Count == JointCount && rig.Bones[HeadJoint].NativeChecksum == 0xDDEC28AF;
}

internal sealed record PspProject8SkaterPortraitMetadata(float IdleDurationSeconds)
    : NativeRenderMetadata("p8_psp_skater_portrait")
{
    // Both retail Skinner prologs set automatic LOD with a bias of -0.5 levels.
    internal const uint InheritedTextureLevel = 0xF80000;
}
