// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares one picture of a PlayStation character in the pose its parts are stored in.</summary>
internal static class PsxCharacterPreview
{
    /// <summary>A character file that is not a skater with a character-select clip of its own.</summary>
    internal static bool IsCandidate(MeshFileEntry entry) =>
        entry is { IsPsx: true, PsxIsSuperModel: true } && !PsxSkaterPreview.IsCandidate(entry);

    internal static MeshPreviewResult? PrepareRest(ModelDocument document, string identity,
        string format, out string? reason, CancellationToken token)
    {
        if (!PsxCharacterSceneAdapter.TryAdaptRest(document, identity, out var scene, out reason, token))
        {
            return null;
        }

        var blends = PsxCharacterSceneAdapter.DisplayBlendMaterials(scene);
        return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(), null,
            $"{format} | {document.TriangleCount:N0} triangles")
        {
            SharedScene = scene,
            SourceDocument = document,
            HasPsxRestCharacter = true,
            // A tile is lit like a portrait over an opaque backdrop, and a blending scene is drawn opaque.
            MatteStillPictures = true,
            DisplayBlends = blends.Length == 0 ? null : new NativeSceneDisplayBlends(scene, scene.DefaultSceneIndex, blends)
        };
    }

    /// <summary>Keeps the whole figure in a tile; these files do not name a head to frame.</summary>
    internal static bool TryFrameWhole(ScenePoseWorkspace pose, Bounds3 bounds, float aspect, out CameraFrame? frame,
        CancellationToken token)
    {
        frame = null;
        return false;
    }
}
