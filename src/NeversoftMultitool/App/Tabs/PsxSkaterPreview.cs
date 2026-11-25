// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares the selected PlayStation skater with its original character-select animation.</summary>
internal static class PsxSkaterPreview
{
    internal static bool IsCandidate(MeshFileEntry entry) =>
        entry.IsPsx && entry.PsxIsSuperModel &&
        (entry.PsxSkater is not null || PsxSkaterSelectPose.GetBankFileName(entry.FileName) is not null);

    internal static MeshPreviewResult? Prepare(ModelDocument document, string identity,
        string format, out string? reason, CancellationToken token)
    {
        if (!PsxSkaterSceneAdapter.TryAdapt(document, identity, out var scene, out reason, token) || scene is null)
            return null;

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

}
