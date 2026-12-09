// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares one picture of a PlayStation character, at rest or posed by the clip it stands in.</summary>
internal static class PsxCharacterPreview
{
    /// <summary>A character file that is not a skater with a character-select clip of its own.</summary>
    internal static bool IsCandidate(MeshFileEntry entry) =>
        entry is { IsPsx: true, PsxIsSuperModel: true } && !PsxSkaterPreview.IsCandidate(entry);

    /// <summary>Adapts the character at rest, or posed by the one clip the parse gave it.</summary>
    /// <param name="document">The parse of the character file.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="entry">The selected row.</param>
    /// <param name="stillFrame">
    ///     Whether this is one picture (a tile or a saved image), which a figure frames like a portrait over a matte;
    ///     the viewer shows the same scene with its ordinary framing.
    /// </param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels the adaptation.</param>
    /// <returns>The native preview, or null with a reason.</returns>
    internal static MeshPreviewResult? PrepareRest(ModelDocument document, string identity,
        MeshFileEntry entry, bool stillFrame, out string? reason, CancellationToken token)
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
            HasPsxFigure = stillFrame && figure,
            HasPsxRestSkater = PsxSkaterPreview.IsCandidate(entry),
            // A prop is pictured from its front; one whose faces all turn the other way, from behind.
            PsxPropShowsOnlyItsBack = !figure && PsxPropFront.ShowsOnlyItsBack(document),
            // A tile is lit like a portrait over an opaque backdrop, and a blending scene is drawn opaque.
            MatteStillPictures = stillFrame,
            DisplayBlends = blends.Length == 0 ? null : new NativeSceneDisplayBlends(scene, scene.DefaultSceneIndex, blends)
        };
    }
}
