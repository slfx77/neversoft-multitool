using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Binds one native Windows character clip to the explicitly selected THPS4 skin and default pose.</summary>
internal static class Thps4PcSkinAnimation
{
    internal static (string Name, SkaAnimation Animation)? Select(MeshImportRequest request, ParsedXbxScene scene)
    {
        if (request.SkaAnimations is not { Count: > 0 } animations) return null;
        if (!Thps4PcDatSceneFile.IsSkinFileName(request.FileName) || animations.Count != 1)
            throw new InvalidDataException("THPS4 Windows skin animation requires one selected clip and a native skin DAT.");

        var skeleton = MeshModelParser.ResolveCompatiblePreparedMeshSkeleton(request, XbxMeshSkeletonDomain.Legacy);
        if (skeleton is not { Version: 1, HasThps4PcDefaultPose: true }
            || !string.Equals(Path.GetExtension(request.PreparedSkeletonSourceName), ".ske", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("THPS4 Windows skin animation requires an explicit V1 SKE enriched with its Windows default pose.");

        var selected = animations[0];
        if (!selected.Animation.IsThps4PcCharacterAnimation
            || selected.Animation.BoneTracks.Length != skeleton.Bones.Length || request.SkaQbKeyBoneMap != null)
            throw new InvalidDataException("The selected Windows character DAT must address the supplied skeleton directly, with one track per bone.");

        ValidateVertices(scene, skeleton.Bones.Length, request.CancellationToken);
        return selected;
    }

    internal static void ValidateVertices(ParsedXbxScene scene, int boneCount, CancellationToken token)
    {
        // PC skins store four literal U16 bone indices alongside four weights, with no remapping table.
        // Check every referenced vertex, including strip connectors, before the geometry writer can fall back to rigid output.
        foreach (var sector in scene.Sectors)
        foreach (var mesh in sector.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.Vertices.Length > 0 && (!sector.IsSkinned || mesh.Vertices.Any(vertex =>
                    !vertex.HasSkinData || !XbxGeometryWriter.HasValidInfluences(vertex, boneCount))))
                throw new InvalidDataException("The THPS4 Windows skin contains vertices without a valid binding to the selected rig.");
        }
    }

    internal static void Attach(ModelDocument document, (string Name, SkaAnimation Animation) selected)
    {
        if (document.Skeletons.Count != 1 || document.TriangleCount == 0)
            throw new InvalidDataException("The THPS4 Windows character rig produced no bound mesh.");

        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [selected], preserveConstantChannels: true);
        if (document.Animations.Count != 1)
            throw new InvalidDataException($"The THPS4 Windows clip '{selected.Name}' produced no animation channels.");
    }

    internal static void AttachSynchronizedProp(ModelDocument document, int skeletonIndex, SkaAnimation prop,
        string clipName, float duration)
    {
        if (document.Animations is not [var clip] || clip.Name != clipName ||
            !float.IsFinite(duration) || duration <= 0 || prop.Duration != duration ||
            !prop.IsThps4PcCharacterAnimation || prop.BoneTracks.Length != document.Skeletons[skeletonIndex].Bones.Count)
        {
            throw new InvalidDataException($"The shop item animation does not match '{clipName}' and its source rig.");
        }

        var before = clip.Channels.Count;
        SkaAnimationWriter.AppendTracks(clip, document.Skeletons[skeletonIndex], skeletonIndex, prop,
            preserveConstantChannels: true);
        if (clip.Channels.Count == before)
        {
            throw new InvalidDataException($"The shop item produced no animated channels for '{clipName}'.");
        }
    }
}
