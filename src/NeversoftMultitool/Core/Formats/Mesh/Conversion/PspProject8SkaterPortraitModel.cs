// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the source-owned skater body and standing action for a head-and-shoulders portrait.</summary>
internal static class PspProject8SkaterPortraitModel
{
    internal const int HeadJoint = 30;
    internal const int JointCount = 52;

    internal static ModelDocument Build(PspRemixSkaterPortraits.Actor actor, CancellationToken token, string? animationName = null)
    {
        var action = animationName is null ? null :
            PspProject8SkaterMotion.FindSelectorAction(animationName) ??
            throw new InvalidDataException($"Unknown Project 8 PSP selector action '{animationName}'.");
        return ReadSelection(actor, (sources, selected) => Compose(sources, actor, selected, action, token), token);
    }

    internal static IReadOnlyList<(string Name, float Duration)> ListActions(PspRemixSkaterPortraits.Actor actor,
        CancellationToken token) => ReadSelection(actor, (sources, _) =>
    {
        var (_, idle, alternate) = PspProject8SkaterMotion.Read(sources, token);
        return new (string, float)[]
        {
            (PspProject8SkaterMotion.IdleName, idle.Duration),
            (PspProject8SkaterMotion.AlternateIdleName, alternate.Duration)
        };
    }, token);

    internal static IReadOnlyList<string?> ProtectedInputs(PspRemixSkaterPortraits.Actor actor)
    {
        var selected = actor.Project8PortraitModel;
        if (selected is null)
        {
            return [actor.Artwork.FileSystemPath];
        }
        if (!Directory.Exists(selected.Owner))
        {
            return [actor.Artwork.FileSystemPath, selected.Owner, Path.ChangeExtension(selected.Owner, ".hed")];
        }
        string[] relativeInputs =
        [
            selected.BodyPath, "pak/qb.pak.psp", "pak/qb.pab.psp", "pak/dbgq.pak.psp", "pak/dbgq.pab.psp",
            "worlds/global/global.pak.psp", "worlds/global/global.pab.psp",
            PspProject8MenuAnimationCatalog.MenuPackage, "worlds/worldzones/z_mainmenu/z_mainmenu.pab.psp",
            "anims/standardkeyq.bin", "anims/standardkeyt.bin"
        ];
        return [actor.Artwork.FileSystemPath, .. relativeInputs.Select(path =>
            FileSystemAssetSource.FindRelativeFile(selected.Owner, path))];
    }

    private static T ReadSelection<T>(PspRemixSkaterPortraits.Actor actor,
        Func<PspRemixParkSources, PspProject8SkaterSelection, T> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = actor.Project8PortraitModel ?? throw new InvalidDataException(
            $"No supported Project 8 PSP portrait for '{actor.Name}'.");
        if (Directory.Exists(selected.Owner))
        {
            return ReadOriginal(new PspRemixParkSources(selected.Owner));
        }
        var archive = ArchiveAssetBackend.TryOpen(selected.Owner) ?? throw new InvalidDataException(
            "The selected Project 8 PSP disc could not be reopened.");
        using (archive.FileSystem)
        {
            if (!PspRemixParkSources.IsDisc(archive))
            {
                throw new InvalidDataException("Invalid Project 8 PSP disc.");
            }
            return ReadOriginal(new PspRemixParkSources(archive));
        }

        T ReadOriginal(PspRemixParkSources sources)
        {
            if (PspProject8SkaterSelection.TryRead(sources, selected.Owner, selected.ActorKey, token) != selected)
            {
                throw new InvalidDataException("The selected Project 8 PSP appearance changed before capture.");
            }
            return read(sources, selected);
        }
    }

    private static ModelDocument Compose(PspRemixParkSources sources, PspRemixSkaterPortraits.Actor actor,
        PspProject8SkaterSelection selected, string? animationName, CancellationToken token)
    {
        var (rig, idle, alternate) = PspProject8SkaterMotion.Read(sources, token);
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
        var initialName = animationName ?? PspProject8SkaterMotion.IdleName;
        var initial = initialName == PspProject8SkaterMotion.AlternateIdleName ? alternate : idle;
        IReadOnlyList<(string Name, SkaAnimation Animation)> actions = animationName is null
            ? [(initialName, initial), (PspProject8SkaterMotion.AlternateIdleName, alternate)]
            : [(initialName, initial)];
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, actions, preserveConstantChannels: true);
        if (document.Animations.Count != actions.Count || document.Animations.Any(action => action.Channels.Count == 0))
        {
            throw new InvalidDataException("The Project 8 PSP portrait action contains no bound channels.");
        }
        document.NativeMetadata.Add(new PspProject8SkaterPortraitMetadata(initial.Duration,
            animationName is null ? alternate.Duration : null, initialName));
        return document;
    }

    internal static bool IsHumanHeadRig(ModelSkeleton rig) =>
        rig.Bones.Count == JointCount && rig.Bones[HeadJoint].NativeChecksum == 0xDDEC28AF;
}

internal sealed record PspProject8SkaterPortraitMetadata(float IdleDurationSeconds, float? AlternateIdleDurationSeconds = null,
    string IdleName = PspProject8SkaterMotion.IdleName)
    : NativeRenderMetadata("p8_psp_skater_portrait")
{
    // Both retail Skinner prologs set automatic LOD with a bias of -0.5 levels.
    internal const uint InheritedTextureLevel = 0xF80000;
}
