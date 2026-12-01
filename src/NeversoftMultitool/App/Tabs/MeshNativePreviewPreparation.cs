// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SceneAlphaMode = Slfx77.Multitool.Core.Models.SceneAlphaMode;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Builds the native preview and capture from the selected gallery row's parsed document.</summary>
internal static class MeshNativePreviewPreparation
{
    /// <summary>Returns an owned native scene when the selected format can represent the whole preview.</summary>
    /// <param name="entry">The gallery row that owns the loose file or archive member.</param>
    /// <param name="document">The original parsed geometry and prepared materials.</param>
    /// <param name="groups">Visibility groups used by the preview controls.</param>
    /// <param name="skaterPngOnly">Restricts batch skater exports to qualified captures.</param>
    /// <param name="gbaInspectionLight">The optional direction for shading a GBA outfit.</param>
    /// <param name="unsupportedReason">The adapter's explanation if it declines the document.</param>
    /// <param name="cancellationToken">Cancels preparation before publication.</param>
    /// <returns>The prepared native preview, or null for the existing compatibility path.</returns>
    internal static MeshPreviewResult? Prepare(MeshFileEntry entry, ModelDocument document,
        IReadOnlyList<ModelVisibilityGroup> groups, bool skaterPngOnly, Vector3? gbaInspectionLight,
        out string? unsupportedReason, CancellationToken cancellationToken)
    {
        unsupportedReason = null;
        if (entry.NdsSkater is not null && MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } dsIdentity &&
            NdsStaticSceneAdapter.TryAdaptSkater(document, dsIdentity, out var dsSkater, out unsupportedReason, cancellationToken))
        {
            var source = (NdsSkaterNativeSource)document.NativeSource!;
            var clip = source.SelectionClip;
            if (clip is not null) dsSkater = clip.CreateScene(dsSkater, source, cancellationToken);
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SharedScene = dsSkater,
                DrawRouteFactory = clip is null ? null : () => new Rendering.NdsSkaterLightRoute(dsSkater, clip),
                SourceDocument = document,
                DisplayBlends = GetParkBlends(dsSkater, cancellationToken),
                OpeningSkaterCamera = source.Portrait?.OpeningCamera()
            };
        }
        if (!skaterPngOnly && (entry.IsLaterPs3Skin || entry.IsLaterXenSkin) && !entry.IsLevelContent &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } skinIdentity &&
            P8SkinSceneAdapter.TryAdapt(document, skinIdentity, out var skinScene, out unsupportedReason, cancellationToken))
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SourceDocument = document,
                SharedScene = skinScene
            };
        }
        if (!skaterPngOnly && entry.IsProvingGroundProp &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } propIdentity)
        {
            var admitted = entry.IsProvingGroundXenProp
                ? ProvingGroundXenParkSceneAdapter.TryAdaptProp(document, propIdentity, out var propScene, out unsupportedReason, cancellationToken)
                : ProvingGroundPs3ParkSceneAdapter.TryAdaptProp(document, propIdentity, out propScene, out unsupportedReason, cancellationToken);
            if (admitted && propScene is not null)
            {
                return new MeshPreviewResult(null, document.TriangleCount, groups, null, propScene.SourceFormat)
                {
                    SourceDocument = document,
                    SharedScene = propScene
                };
            }
        }
        if ((entry.Thug2XbxPark is not null || entry.Thps4PcPark is not null || entry.PspRemixPark is not null ||
             entry.IsNativeXboxOrPs3Park) &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } parkIdentity)
        {
            var underground = entry.Thug2XbxPark;
            SharedDocument? park;
            bool admitted;
            if (entry.IsProvingGroundPs3Park)
            {
                admitted = ProvingGroundPs3ParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.IsProvingGroundXenPark)
            {
                admitted = ProvingGroundXenParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.IsP8Ps3Park)
            {
                admitted = P8Ps3ParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.IsP8XenPark)
            {
                admitted = P8XenParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.IsThawXenPark)
            {
                admitted = ThawXenParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.PspRemixPark is { } pspPark)
            {
                admitted = PspRemixParkSceneAdapter.TryAdapt(document, parkIdentity, pspPark, out park, out unsupportedReason, cancellationToken);
            }
            else if (underground is not null)
            {
                admitted = Thug2XbxParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else
            {
                admitted = Thps4PcParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            if (admitted && park is not null)
            {
                var project8 = entry.PspRemixPark is { } psp ? PspProject8ParkFocus.Measure(psp, document, cancellationToken) : null;
                return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                    entry.IsNativeXboxOrPs3Park ? park.SourceFormat : entry.FormatDisplay)
                {
                    SourceDocument = document,
                    SharedScene = park,
                    DisplayBlends = GetParkBlends(park, cancellationToken),
                    Project8Park = project8,
                    ParkFocus = entry.Thug2XbxPark is { } xbox
                        ? Thug2XbxParkFocusSource.Measure(xbox, entry.Source, document, cancellationToken) : project8?.Bounds
                };
            }
        }
        if (entry.IsShopSkater && MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } shopIdentity &&
            XbxShopSkaterSceneAdapter.TryAdapt(document, shopIdentity, out var shopScene, out unsupportedReason, cancellationToken))
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SourceDocument = document,
                SharedScene = shopScene
            };
        }
        if (!entry.IsLevelContent && (entry.Format == "DDM" || entry.IsRwDff || entry.IsThps3Skater) &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } sourceIdentity)
        {
            var admitted = entry.IsRwDff || entry.IsThps3Skater
                ? DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, sourceIdentity,
                    out var scene, out unsupportedReason, cancellationToken)
                : DdmNeutralSceneAdapter.TryAdaptForNativePreview(document, sourceIdentity,
                    out scene, out unsupportedReason, cancellationToken);
            if (admitted && scene is not null)
            {
                var triangles = scene.Meshes.Sum(static mesh => mesh.Primitives.Sum(static primitive => primitive.Indices.Count / 3));
                return new MeshPreviewResult(null, triangles, groups, null,
                    $"{entry.FormatDisplay} | {triangles:N0} triangles")
                {
                    SharedScene = scene,
                    SourceDocument = document,
                    DrawRouteFactory = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                        ? () => new Rendering.DffPs2SkinSceneRoute(scene) : null,
                    ColorDomain = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                        ? NativeSceneColorDomain.DisplaySrgbOpaque : NativeSceneColorDomain.LinearLightSrgb
                };
            }
        }
        if ((entry.IsNdsLevel || entry.IsGbaLevel || entry.IsZodiacRider || entry.IsGbaModel && !entry.IsLevelContent) &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } handheldIdentity)
        {
            SharedDocument? handheldScene;
            var admitted = document.SourceKind switch
            {
                ModelSourceKind.NdsLevel => NdsLevelSceneAdapter.TryAdapt(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken),
                ModelSourceKind.GbaLevel => GbaLevelSceneAdapter.TryAdapt(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken),
                _ => GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken, inspectionLightDirection: gbaInspectionLight)
            };
            if (admitted)
            {
                return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                    $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
                {
                    SharedScene = handheldScene,
                    SourceDocument = document
                };
            }
        }
        if (!skaterPngOnly && entry.IsN64Model && !entry.IsLevelContent &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } n64Identity &&
            N64StaticSceneAdapter.TryAdapt(document, n64Identity, out var n64Scene, out unsupportedReason, cancellationToken))
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SharedScene = n64Scene,
                SourceDocument = document
            };
        }
        if (PsxSkaterPreview.IsCandidate(entry) && MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } skaterIdentity)
        {
            var skater = PsxSkaterPreview.Prepare(document, skaterIdentity, entry.FormatDisplay,
                out unsupportedReason, cancellationToken);
            if (skater is not null)
            {
                return skater;
            }
        }
        else if (!skaterPngOnly && !entry.IsLevelContent && document.SourceKind == ModelSourceKind.Psx &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } psxIdentity)
        {
            var revision = document.NativeSource is PsxNativeSource native ? native.File.Version : (ushort)0;
            SharedDocument? psxScene;
            var admitted = revision switch
            {
                3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken),
                4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken),
                _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken)
            };
            if (admitted && psxScene is not null)
            {
                return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                    $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
                {
                    SharedScene = psxScene,
                    SourceDocument = document,
                    DrawRouteFactory = () => new Rendering.PsxV6StaticSceneRoute(psxScene, revision)
                };
            }
        }
        return null;
    }

    /// <summary>Declares the stock blended surfaces actually drawn by the selected park and its sky.</summary>
    /// <param name="park">The validated park scene.</param>
    /// <param name="token">Cancels traversal.</param>
    /// <returns>The blended material ordinals, or null for an opaque park.</returns>
    internal static NativeSceneDisplayBlends? GetParkBlends(SharedDocument park, CancellationToken token)
    {
        var materials = new HashSet<int>();
        var nodes = new Stack<int>(park.Scenes[park.DefaultSceneIndex].RootNodeIndices);
        while (nodes.TryPop(out var index))
        {
            token.ThrowIfCancellationRequested();
            var node = park.Nodes[index];
            foreach (var child in node.Children)
            {
                nodes.Push(child);
            }
            if (node.MeshIndex is not { } mesh)
            {
                continue;
            }
            foreach (var primitive in park.Meshes[mesh].Primitives)
            {
                if (primitive.MaterialIndex is { } material && park.Materials[material].AlphaMode == SceneAlphaMode.Blend)
                {
                    materials.Add(material);
                }
            }
        }
        return materials.Count == 0 ? null : new NativeSceneDisplayBlends(park, park.DefaultSceneIndex, [.. materials]);
    }
}
