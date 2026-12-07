// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares one picture of a PlayStation character, at rest or posed by the clip it stands in.</summary>
internal static class PsxCharacterPreview
{
    /// <summary>A character file that is not a skater with a character-select clip of its own.</summary>
    internal static bool IsCandidate(MeshFileEntry entry) =>
        entry is { IsPsx: true, PsxIsSuperModel: true } && !PsxSkaterPreview.IsCandidate(entry);

    internal static MeshPreviewResult? PrepareRest(ModelDocument document, string identity,
        MeshFileEntry entry, out string? reason, CancellationToken token)
    {
        if (!PsxCharacterSceneAdapter.TryAdaptRest(document, identity, entry.FileName, out var scene, out reason, token))
        {
            return null;
        }

        var blends = PsxCharacterSceneAdapter.DisplayBlendMaterials(scene);
        var figure = document.NativeSource is PsxNativeSource native &&
            PsxCharacterSubject.IsFigure(native, entry.FileName, entry.PsxCharacterBio is not null);
        return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(), null,
            $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
        {
            SharedScene = scene,
            SourceDocument = document,
            HasPsxRestCharacter = true,
            HasPsxFigure = figure,
            // A prop is pictured from its front; one whose faces all turn the other way, from behind.
            PsxPropShowsOnlyItsBack = !figure && PsxPropFront.ShowsOnlyItsBack(document),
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
