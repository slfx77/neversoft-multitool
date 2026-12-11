// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>Prepares the preview of one selected character clip, natively where an adapter admits it.</summary>
internal static class MeshAnimatedPreviewPreparation
{
    /// <summary>Builds the original selected clip once and retains it for lazy compatibility after native admission.</summary>
    /// <param name="character">The request-retained original model and companion namespace.</param>
    /// <param name="animation">The exact selected source clip.</param>
    /// <param name="visibility">Immutable click-time visibility choices.</param>
    /// <param name="animationSourceRig">The original optional animation-source rig.</param>
    /// <param name="oneShot">The existing source-family end-of-clip policy.</param>
    /// <param name="retainedXbxTargetRig">The exact selected target rig.</param>
    /// <param name="preferNative">Whether the caller has a matching source snapshot and native model presenter.</param>
    /// <param name="token">Cancels before and after the existing parser and before publication.</param>
    /// <returns>A direct Shared morph scene or the original encoded compatibility result and diagnostics.</returns>
    /// <exception cref="Exception">Original parser, adapter, encoding or cancellation failures propagate.</exception>
    internal static MeshPreviewResult Prepare(MeshFileEntry character, AnimationProbe animation,
        IReadOnlyDictionary<string, bool>? visibility, SkaAnimationSourceRig? animationSourceRig, bool oneShot,
        XbxSkeletonSelection? retainedXbxTargetRig, bool preferNative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (preferNative && character is { HasIndexedNdsSkaterClips: true, NdsSkater: { } skater } &&
            animation.Source is NdsAnimationSource clip && ReferenceEquals(clip.ModelSource, skater.Source))
        {
            var posed = NdsSkaterModel.BuildActionPreview(skater, clip.ClipIndex, token);
            if (MeshNativePreviewPreparation.Prepare(character, posed, [], false, null, out _, token) is { } preview)
            {
                return preview with
                {
                    Description = $"{character.FormatDisplay} | {animation.DisplayName} | {posed.TriangleCount:N0} triangles",
                    ReadAnimatedCompatibilityDocument = readToken => NdsSkaterModel.Build(skater, readToken, clip.ClipIndex)
                };
            }
        }
        var (document, error) = CharacterAnimationConverter.BuildDocument(character, [animation], visibility,
            animationSourceRig, oneShot, retainedXbxTargetRig, token);
        token.ThrowIfCancellationRequested();
        if (document is null)
        {
            return new MeshPreviewResult(null, 0, [], error ?? "Preview build returned no geometry.",
                $"{character.FormatDisplay} | {animation.DisplayName} | {animation.DurationSec:0.00} s | 0 triangles");
        }
        string? unsupportedReason = null;
        if (preferNative && (character.HasThps4PcShopClips || character.HasProject8PspSelectorActions) &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(character) is { } shopIdentity &&
            XbxShopSkaterSceneAdapter.TryAdapt(document, shopIdentity, out var shopScene, out unsupportedReason, token))
        {
            return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(),
                "Preview build returned no geometry.",
                $"{character.FormatDisplay} | {animation.DisplayName} | {animation.DurationSec:0.00} s | " +
                $"{document.TriangleCount:N0} triangles")
            {
                SharedScene = shopScene,
                SourceDocument = document
            };
        }
        if (preferNative && character.IsRwDff &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(character) is { } dffIdentity &&
            DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, dffIdentity,
                out var dffScene, out unsupportedReason, token))
        {
            return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(),
                "Preview build returned no geometry.",
                $"{character.FormatDisplay} | {animation.DisplayName} | {document.TriangleCount:N0} triangles")
            {
                SharedScene = dffScene,
                SourceDocument = document,
                DrawRouteFactory = DffPs2SkinSceneAdapter.UsesNativeRoute(dffScene)
                    ? () => new Rendering.DffPs2SkinSceneRoute(dffScene) : null,
                ColorDomain = DffPs2SkinSceneAdapter.UsesNativeRoute(dffScene)
                    ? NativeSceneColorDomain.DisplaySrgbOpaque : NativeSceneColorDomain.LinearLightSrgb
            };
        }
        if (preferNative && character.IsHandheldMorphCharacter &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(character) is { } sourceIdentity)
        {
            var clips = CharacterAnimationConverter.GbaClipIndices(character, [animation]);
            if (clips.Count == 1 && GbaMorphSceneAdapter.TryAdaptForNativePreview(document, sourceIdentity,
                clips[0], out var scene, out unsupportedReason, token))
            {
                return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(),
                    "Preview build returned no geometry.",
                    $"{character.FormatDisplay} | {animation.DisplayName} | " +
                    $"{animation.DurationSec:0.00} s | {document.TriangleCount:N0} triangles")
                {
                    SharedScene = scene,
                    SourceDocument = document
                };
            }
        }
        // A PlayStation figure or skater plays the chosen clip natively; what it cannot draw is left out by name.
        if (preferNative && character is { IsPsx: true, PsxIsSuperModel: true } &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(character) is { } psxIdentity &&
            PsxCharacterAnimationPreview.Prepare(character, document, psxIdentity,
                $"{character.FormatDisplay} | {animation.DisplayName} | " +
                $"{animation.DurationSec:0.00} s | {document.TriangleCount:N0} triangles",
                oneShot, out unsupportedReason, token) is { } psx)
        {
            return psx;
        }
        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        token.ThrowIfCancellationRequested();
        if (triangles == 0 || glb is null)
        {
            return new MeshPreviewResult(null, 0, [], "Mesh has no triangles after skinning.",
                $"{character.FormatDisplay} | {animation.DisplayName} | {animation.DurationSec:0.00} s | 0 triangles");
        }
        return new MeshPreviewResult(glb, triangles, document.VisibilityGroups.ToArray(),
            "Preview build returned no geometry.",
            $"{character.FormatDisplay} | {animation.DisplayName} | " +
            $"{animation.DurationSec:0.00} s | {triangles:N0} triangles")
        {
            UnsupportedReason = unsupportedReason
        };
    }
}
