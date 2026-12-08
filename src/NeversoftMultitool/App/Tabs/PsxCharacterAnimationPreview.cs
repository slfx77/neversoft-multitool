// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares a PlayStation figure or skater playing a clip chosen in the Animations panel, in the native view.</summary>
/// <remarks>
///     A skater keeps its route's checks (<see cref="PsxSkaterSceneAdapter.TryAdaptClip" />); any other figure goes
///     through <see cref="PsxCharacterClipAdmission" />, which names the parts it leaves out. A PlayStation file's clip
///     holds whole frames, one per 30 Hz tick, so the native view steps like the game.
/// </remarks>
internal static class PsxCharacterAnimationPreview
{
    /// <summary>Adapts the parsed character and its one chosen clip.</summary>
    /// <param name="character">The selected character row.</param>
    /// <param name="document">The parse of the character with the chosen clip.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="description">The preview's summary line.</param>
    /// <param name="oneShot">Whether the source family's end-of-clip policy plays the clip once.</param>
    /// <param name="reason">Why the native view does not take the character.</param>
    /// <param name="token">Cancels the adaptation.</param>
    /// <returns>The native preview, or null with a reason.</returns>
    internal static MeshPreviewResult? Prepare(MeshFileEntry character, ModelDocument document, string identity,
        string description, bool oneShot, out string? reason, CancellationToken token)
    {
        SharedModelDocument? scene;
        IReadOnlyList<string> notDrawn = [];
        if (PsxSkaterPreview.IsCandidate(character))
        {
            if (!PsxSkaterSceneAdapter.TryAdaptClip(document, identity, out scene, out reason, token))
            {
                return null;
            }
        }
        else if (!PsxCharacterClipAdmission.TryAdaptClips(document, identity, character.FileName, out scene,
                     out notDrawn, out reason, token))
        {
            return null;
        }

        var blends = PsxCharacterSceneAdapter.DisplayBlendMaterials(scene);
        return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(), null, description)
        {
            SharedScene = scene,
            SourceDocument = document,
            HasPsxAnimatedCharacter = true,
            PlaysClipOnce = oneShot,
            NotDrawn = notDrawn,
            DisplayBlends = blends.Length == 0 ? null : new NativeSceneDisplayBlends(scene, scene.DefaultSceneIndex, blends)
        };
    }
}
