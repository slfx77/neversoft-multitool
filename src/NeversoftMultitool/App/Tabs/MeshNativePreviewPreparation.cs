// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SceneAlphaMode = Slfx77.Multitool.Core.Models.SceneAlphaMode;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Builds the native preview and capture from the selected gallery row's parsed document.</summary>
internal static class MeshNativePreviewPreparation
{
    /// <summary>Builds the source level's collision classes as ordered, independently colored line runs.</summary>
    internal static NativeSceneCollisionOverlay? CreatePsxCollisionOverlay(ModelDocument document, AssetSource source,
        string fileName, CancellationToken token)
    {
        var batches = PsxCollisionWireframe.Build(document, source, fileName, token);
        if (batches.Count == 0)
        {
            return null;
        }

        var vertices = batches.SelectMany(static batch => batch.Vertices).ToArray();
        var colors = batches.Select(static batch => new NativeSceneCollisionColorRun(batch.Vertices.Length, batch.Color)).ToArray();
        return NativeSceneCollisionOverlay.FromColorRuns(vertices, colors);
    }

    internal static MeshPreviewResult PrepareZodiacThumbnail(MeshFileEntry entry, CancellationToken token)
    {
        var document = ZodiacRiderNativeSource.ReadOpeningPose(entry.Source, entry.ZodiacOutfitIndex, token);
        return Prepare(entry, document, [], skaterPngOnly: false, gbaInspectionLight: null, out var reason, token)
            ?? new MeshPreviewResult(null, document.TriangleCount, null, null, entry.FormatDisplay)
            {
                UnsupportedReason = reason
            };
    }

    internal static string? GetSourceIdentity(MeshFileEntry entry)
    {
        if (entry.DhjHandsetRider is { } handsetRider)
        {
            return handsetRider.Identity;
        }
        if (entry.DhjLevel is { } handsetTrack)
        {
            return handsetTrack.Identity;
        }
        if (entry.ScannedSkaterIdentity is { } skaterIdentity)
        {
            return skaterIdentity;
        }
        var suffix = (entry.NamedSkaterId ?? entry.NdsSkater?.Id) is { } id ? "::skater/" + id : string.Empty;
        if (entry is { IsZodiacRider: true, ZodiacOutfitIndex: > 0 })
        {
            suffix = FormattableString.Invariant($"::outfit/{entry.ZodiacOutfitIndex:D2}");
        }
        if (entry.Source is ArchiveAssetSource archive && entry.SourceLifetime is { } owner)
        {
            var reference = owner.GetReference(archive);
            return $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}{suffix}";
        }
        if (entry.Source is ArchiveAssetSource captured && entry.NativeArchiveInput is { } input)
        {
            var reference = input.GetReference(captured);
            return $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}{suffix}";
        }
        return entry.Source.FileSystemPath is { } path ? Path.GetFullPath(path) + suffix : null;
    }

    /// <summary>Returns an owned native scene when the selected format can represent the whole preview.</summary>
    /// <param name="entry">The gallery row that owns the loose file or archive member.</param>
    /// <param name="document">The original parsed geometry and prepared materials.</param>
    /// <param name="groups">Visibility groups used by the preview controls.</param>
    /// <param name="skaterPngOnly">Restricts batch skater exports to qualified captures.</param>
    /// <param name="gbaInspectionLight">The optional direction for shading a GBA outfit.</param>
    /// <param name="unsupportedReason">The adapter's explanation if it declines the document.</param>
    /// <param name="cancellationToken">Cancels preparation before publication.</param>
    /// <param name="animateWibble">Prepares live playback for qualified Proving Ground Xbox 360 Bedroom materials.</param>
    /// <param name="stillFrame">Admits PS1 colour pulses and texture wibbles at their stored state, for one picture.</param>
    /// <returns>The prepared native preview, or null for the existing compatibility path.</returns>
    internal static MeshPreviewResult? Prepare(MeshFileEntry entry, ModelDocument document,
        IReadOnlyList<ModelVisibilityGroup> groups, bool skaterPngOnly, Vector3? gbaInspectionLight,
        out string? unsupportedReason, CancellationToken cancellationToken, bool animateWibble = false,
        bool stillFrame = false)
    {
        unsupportedReason = null;
        if (!skaterPngOnly && entry.DhjHandsetRider is { } handsetRider &&
            DhjLevelSceneAdapter.TryAdaptRider(document, handsetRider.Identity, out var riderScene,
                out unsupportedReason, cancellationToken))
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, riderScene.SourceFormat)
            {
                SourceDocument = document,
                SharedScene = riderScene
            };
        }
        if (!skaterPngOnly && document.SourceKind == ModelSourceKind.Navigation &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } navigationIdentity)
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SharedScene = NavigationMeshModel.CreateScene(document, navigationIdentity, cancellationToken),
                SourceDocument = document
            };
        }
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
            IReadOnlyList<P8Ps3TerrainDraw> terrain = [];
            bool admitted;
            if (entry.IsProvingGroundPs3Park)
            {
                admitted = ProvingGroundPs3ParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason, cancellationToken);
            }
            else if (entry.IsProvingGroundXenPark)
            {
                admitted = ProvingGroundXenParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out unsupportedReason,
                    cancellationToken, animateWibble);
            }
            else if (entry.IsP8Ps3Park)
            {
                admitted = P8Ps3ParkSceneAdapter.TryAdapt(document, parkIdentity, out park, out terrain,
                    out unsupportedReason, cancellationToken);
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
                var terrainTextures = terrain.Count == 0 ? null : Rendering.P8Ps3TerrainLightRoute.CreateTextures(park, terrain);
                var project8 = entry.PspRemixPark is { } psp ? PspProject8ParkFocus.Measure(psp, document, cancellationToken) : null;
                var description = entry.IsNativeXboxOrPs3Park ? park.SourceFormat : entry.FormatDisplay;
                if (terrainTextures is not null)
                {
                    description = "Project 8 PS3 park (baked terrain lighting)";
                }
                return new MeshPreviewResult(null, document.TriangleCount, groups, null, description)
                {
                    SourceDocument = document,
                    SharedScene = park,
                    DrawRouteFactory = terrainTextures is null ? null : () => new Rendering.P8Ps3TerrainLightRoute(park, terrain),
                    ApplicationTextures = terrainTextures,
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
        var skaterDeclined = false;
        if (PsxSkaterPreview.IsCandidate(entry) && MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } skaterIdentity)
        {
            var skater = PsxSkaterPreview.Prepare(document, skaterIdentity, entry.FormatDisplay,
                out unsupportedReason, cancellationToken);
            if (skater is not null)
            {
                return skater;
            }

            skaterDeclined = true;
        }
        var interactiveLevel = entry.IsLevelContent && !stillFrame;
        var revision = document.NativeSource is PsxNativeSource native ? native.File.Version : (ushort)0;
        // Any other PS1 character, and a skater without its own character-select clip (THPS1's January prototype),
        // shows at rest, or posed by the clip it stands in when the parse gave it one, both in one picture and in the
        // viewer; a clip chosen in the Animations panel plays through its own preparation.
        if (!skaterPngOnly && (skaterDeclined || PsxCharacterPreview.IsCandidate(entry)) &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } characterIdentity)
        {
            var character = PsxCharacterPreview.PrepareRest(document, characterIdentity, entry, stillFrame,
                out unsupportedReason, cancellationToken);
            if (character is not null)
            {
                return character;
            }
        }
        else if (!skaterPngOnly && document.SourceKind == ModelSourceKind.Psx &&
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is { } psxIdentity)
        {
            var ngageCandidate = interactiveLevel && NgageLevelPreview.IsCandidate(entry, revision, cancellationToken);
            var livePsxLevel = interactiveLevel && !ngageCandidate;
            if (livePsxLevel && revision is not (3 or 4))
            {
                return null;
            }
            var subset = entry.IsLevelContent ? PsxNativeSceneSubset.Create(document, cancellationToken) : null;
            var drawn = subset?.Document ?? document;
            if (livePsxLevel && !ReferenceEquals(drawn, document))
            {
                unsupportedReason = "The native route does not draw every part of this level.";
                return null;
            }
            SharedDocument? psxScene;
            // The N-Gage route shows colour pulses and texture wibbles at their stored state.
            var admitted = revision switch
            {
                3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(drawn, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken, stillFrame),
                4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(drawn, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken, stillFrame || (interactiveLevel && ngageCandidate)),
                _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(drawn, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken)
            };
            // A registered N-Gage level region draws through its own route, as the port's software GPU draws it.
            string? ngageDeclined = null;
            if (admitted && psxScene is not null &&
                (ngageCandidate || !interactiveLevel && NgageLevelPreview.IsCandidate(entry, revision, cancellationToken)))
            {
                var ngage = NgageLevelPreview.TryPrepare(entry, document, groups, drawn, psxScene,
                    subset?.NotDrawn ?? [], out ngageDeclined, cancellationToken);
                if (ngage is not null)
                {
                    return ngage;
                }
            }
            if (interactiveLevel && ngageCandidate)
            {
                unsupportedReason ??= ngageDeclined;
                return null;
            }
            if (admitted && psxScene is not null)
            {
                var backdrop = PsxSceneSky.Backdrop(psxScene);
                // A level paints its faces in the order its build's ordering table gives them; where the inputs are
                // not all read, depth decides and the Not drawn list says so.
                PsxSceneOrdering? ordering = null;
                string? orderingReason = null;
                if (revision != 6 && (entry.IsLevelContent || PsxSceneOrdering.HasParkFaces(drawn)))
                {
                    ordering = PsxSceneOrdering.TryCreate(drawn, out orderingReason, cancellationToken);
                }
                if (livePsxLevel && ordering is null)
                {
                    unsupportedReason = orderingReason;
                    return null;
                }
                var notDrawn = new List<string>(subset?.NotDrawn ?? []);
                if (ngageDeclined is not null)
                {
                    notDrawn.Add("N-Gage raster: the PS1 route draws this level. " + ngageDeclined);
                }
                if (ordering is not null)
                {
                    notDrawn.AddRange(ordering.Notes);
                }
                else if (orderingReason is not null)
                {
                    notDrawn.Add("Ordering: depth decides what covers what, as " + orderingReason);
                }
                Func<INativeSceneDrawRoute> drawRoute;
                Func<ScenePs1GpuViewerSettings?, bool, Func<INativeSceneDrawRoute>>? packetDrawRoute = null;
                if (revision == 6)
                {
                    psxScene = PsxGpuProgramWriter.AttachDisplay(psxScene);
                    drawRoute = ScenePs1GpuRouteFactory.ForDocument(psxScene,
                        Rendering.PsxDisplayCornerSource.CreateFactory(psxScene));
                }
                else if (PsxGpuProgramWriter.AttachPackets(psxScene, drawn, revision, ordering) is { } sharedPackets)
                {
                    psxScene = sharedPackets;
                    var packetScene = psxScene;
                    var cornerFactory = Rendering.PsxPacketCornerSource.CreateFactory(packetScene);
                    packetDrawRoute = (settings, inspectionFill) => ScenePs1GpuRouteFactory.ForDocument(packetScene,
                        cornerFactory, new ScenePs1GpuRouteOptions { ViewerSettings = settings, InspectionFill = inspectionFill });
                    drawRoute = packetDrawRoute(null, false);
                }
                else
                {
                    if (livePsxLevel)
                    {
                        unsupportedReason = "The level could not be mapped to the shared PS1 packet renderer.";
                        return null;
                    }
                    var packetScene = psxScene;
                    drawRoute = () => new Rendering.PsxV6StaticSceneRoute(packetScene, revision, ordering: ordering);
                }
                var shownTriangles = ModelVisibilityMembership.HasMemberGroups(document)
                    ? ModelVisibilityMembership.CountShownTriangles(document,
                        ModelVisibilityMembership.ResolveStates(document, null))
                    : document.TriangleCount;
                return new MeshPreviewResult(null, shownTriangles, groups, null,
                    $"{entry.FormatDisplay} | {shownTriangles:N0} triangles")
                {
                    SharedScene = psxScene,
                    SourceDocument = document,
                    DrawRouteFactory = drawRoute,
                    PsxPacketDrawRouteFactory = packetDrawRoute,
                    IsLivePsxLevel = livePsxLevel,
                    PsxOrdering = ordering,
                    // PS1 blend equations work on frame-buffer values, so a blending packet scene draws in display space.
                    ColorDomain = revision != 6 && PsxPacketBlend.HasBlend(psxScene)
                        ? NativeSceneColorDomain.DisplaySrgbOpaque : NativeSceneColorDomain.LinearLightSrgb,
                    // One picture of such a scene still gets a transparent background, like every other model, unless
                    // the level names the colour the game clears its frame to.
                    MatteStillPictures = revision != 6 && PsxPacketBlend.HasBlend(psxScene) && backdrop is null,
                    Backdrop = backdrop,
                    NotDrawn = notDrawn
                };
            }
        }
        return null;
    }

    /// <summary>Checks that the prepared Project 8 scene contains the requested collision draw.</summary>
    internal static bool HasPreparedCollisionOverlay(MeshPreviewResult result)
    {
        if (result.SharedScene is not
            { SourceFormat: P8Ps3ParkSceneAdapter.SourceFormat or P8XenParkSceneAdapter.SourceFormat } scene ||
            result.SourceDocument?.NativeMetadata.OfType<CollisionOverlayRenderMetadata>()
                .SingleOrDefault() is not { TriangleCount: > 0 } overlay)
        {
            return false;
        }

        const string name = CollisionGeometryWriter.OverlayName;
        return scene.Scenes[scene.DefaultSceneIndex].RootNodeIndices.Any(root =>
            scene.Nodes[root] is { Name: name, MeshIndex: { } mesh } &&
            scene.Meshes[mesh] is { Name: name, Primitives: [var primitive] } &&
            primitive.Name == name && primitive.Indices.Count / 3 == overlay.TriangleCount &&
            primitive.MaterialIndex is { } material &&
            scene.Materials[material] is { Name: name, AlphaMode: SceneAlphaMode.Blend, BaseColor.W: > 0f and < 1f });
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
