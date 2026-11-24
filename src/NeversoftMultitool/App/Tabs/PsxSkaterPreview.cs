// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares the selected PlayStation skater with its original character-select animation.</summary>
internal static class PsxSkaterPreview
{
    internal static bool IsCandidate(MeshFileEntry entry) =>
        entry.IsPsx && entry.PsxIsSuperModel &&
        (entry.Thps2PsxSkater is not null || PsxSkaterSelectPose.GetBankFileName(entry.FileName) is not null);

    internal static MeshPreviewResult? Prepare(ModelDocument document, AssetSource source, string identity,
        string format, bool hasRosterPose, out string? reason, CancellationToken token)
    {
        reason = "The matching PlayStation character-select pose could not be read.";
        if (document.NativeSource is not PsxNativeSource native || document.Skeletons.Count != 1)
        {
            return null;
        }

        var originalClipCount = document.Animations.Count;
        if (!hasRosterPose)
        {
            if (PsxSkaterSelectPose.TryRead(source, native.File, token) is not { } pose) return null;
            PsxAnimationChannelWriter.PopulatePsxAnimations(document, native.File, 0,
                [(PsxSkaterSelectPose.ClipName, pose)], new PsxAnimationOptions());
        }
        if (!PsxSkaterSceneAdapter.TryAdapt(document, identity, out var scene, out reason, token) || scene is null)
        {
            // A declined native pose must not change the compatibility model encoded by the caller.
            document.Animations.RemoveRange(originalClipCount, document.Animations.Count - originalClipCount);
            return null;
        }

        var blends = PsxSkaterSceneAdapter.DisplayBlendMaterials(scene);
        return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(), null,
            $"{format} | {document.TriangleCount:N0} triangles")
        {
            SharedScene = scene,
            SourceDocument = document,
            HasPsxCharacterSelectPose = true,
            DisplayBlends = blends.Length == 0 ? null : new NativeSceneDisplayBlends(scene, scene.DefaultSceneIndex, blends)
        };
    }

    internal static bool CanCapture(MeshPreviewResult? prepared, SharedModelDocument scene, SceneCaptureState state) =>
        prepared is { HasPsxCharacterSelectPose: true } && ReferenceEquals(prepared.SharedScene, scene) &&
        state.ClipIndex == 0 && state.AnimationLayers is not { Count: > 0 } && scene.Animations.Count == 1 &&
        scene.Animations[0].DurationSeconds is { } duration && state.ClipTimeSeconds <= duration;
}
