using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     PSX level/object mesh nodes: per-face colour/UV emission with the
///     semi-transparent decal lift and per-mesh node placement.
/// </summary>
internal static class PsxGeometryWriter
{
    /// <summary>
    ///     One separation step for coplanar layer stacks, in glTF units. The
    ///     PS1 has no depth buffer — transparent shadows and opaque decals
    ///     alike can sit exactly coplanar with their base face and win by draw
    ///     order — but depth-tested glTF viewers z-fight. Read at TWO places:
    ///     opaque overlays carry rank × step as node-transform BlendOffset
    ///     metadata (vertices stay authored), semi-transparent faces bake
    ///     steps × step into their vertices. The two mechanisms share one
    ///     plane, so a transparent face overlapping an opaque overlay steps
    ///     OVER it (FindSemiTransparentLayerSteps' clearance rule; before
    ///     2026-08-17 both took one step and landed exactly coplanar — skb1's
    ///     water vs its duplicate floor tiles). 0.25 is below the minimum
    ///     level-geometry grid step (1 raw unit / 2.25 ≈ 0.44), so a single
    ///     step is invisible; stacked steps (2 = 0.50, corpus max 3 = 0.75)
    ///     exceed one grid step and are accepted as the cost of separating
    ///     layers the source resolved by draw order alone.
    /// </summary>
    private const float PsxOverlayFaceLift = 0.25f;

    public static void PopulatePsx(
        ModelDocument document,
        PsxMeshFile psxFile,
        MeshChecksumTextureResolver? textureProvider,
        PshFile? pshFile = null,
        bool flatSkeleton = false,
        IReadOnlySet<int>? flatBoneIndices = null,
        PsxSplineClawLocator.ResolvedClaw? splineClaw = null,
        IReadOnlyList<PsxSplineControllerChain>? splineChains = null,
        IReadOnlySet<int>? hiddenObjectIndices = null,
        bool reconstructSplineAppendages = false,
        string nodeNamePrefix = "object",
        PsxGeometryWriterContext? context = null,
        IReadOnlyDictionary<int, IReadOnlyList<PsxLevelObjectPlacement>>? objectPlacements = null,
        IReadOnlySet<int>? skyObjectIndices = null,
        IReadOnlyDictionary<int, int>? skyLayerOrder = null,
        uint? skyColor = null,
        PsxGhostEmissionOptions? ghostOptions = null,
        IReadOnlyDictionary<PsxPlacedFaceInstanceKey, PsxCoplanarOverlayAssignment>?
            placedCoplanarOverlays = null,
        PsxNodePass pass = PsxNodePass.Geometry,
        string? sourceFileName = null,
        IReadOnlySet<int>? skyUnregisteredObjectIndices = null,
        bool skyStartNodeNotProven = false)
    {
        if (PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(psxFile))
        {
            PsxSkinnedGeometryWriter.PopulatePsxSkinned(
                document, psxFile, pshFile, textureProvider,
                flatSkeleton, flatBoneIndices, splineClaw,
                splineChains, hiddenObjectIndices,
                reconstructSplineAppendages, context?.EngineLight, context?.EngineProfile.WibbleSineGate);
            ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
            return;
        }

        context ??= new PsxGeometryWriterContext();
        // A named preset wins; otherwise items are lit by the default rig when the game's executable carries it.
        var engineLight = context.EngineLight ?? PsxEngineLight.ForStaticItems(psxFile, context.EngineProfile);
        var textureDims = context.TextureDimensions;
        var materialCache = context.Materials;
        var textures = new PsxFaceTextureBinding(textureProvider);
        var coplanarOverlays = PsxCoplanarOverlayDetector.FindGroups(psxFile);
        // Placed cross-file groups are local to this writer call. Offset them
        // beyond the intrinsic per-file groups so unrelated faces cannot merge
        // into one (group, rank) mesh and inherit the wrong separation normal.
        var placedCoplanarGroupOffset = coplanarOverlays.Count == 0
            ? 0
            : coplanarOverlays.Values.Max(static assignment => assignment.GroupId) + 1;
        var semiTransparentLiftSteps = PsxCoplanarOverlayDetector.FindSemiTransparentLayerSteps(
            psxFile, coplanarOverlays);
        var semiTransparentLiftDirections = BuildSemiTransparentLiftDirections(psxFile);
        var untexturedMaterial = context.UntexturedMaterialIndex ??=
            ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial
            {
                Name = "untextured",
                // Flat PS1 primitives already carry their final display RGB.  A
                // grey material multiplier changes the authored colour a second
                // time, so keep the material neutral.
                BaseColor = Vector4.One,
                DoubleSided = false
            });

        foreach (var objectIndex in EmissionOrder(psxFile.Objects.Count, skyObjectIndices, skyLayerOrder))
        {
            var obj = psxFile.Objects[objectIndex];
            if (obj.MeshIndex >= psxFile.Meshes.Count)
            {
                continue;
            }

            if (hiddenObjectIndices?.Contains(objectIndex) == true)
            {
                continue;
            }

            var isSky = skyObjectIndices?.Contains(objectIndex) == true;
            var skyLayerIndex = isSky && skyLayerOrder?.TryGetValue(objectIndex, out var rank) == true
                ? rank
                : 0;
            var sky = isSky
                ? new PsxSkyRenderMetadata(skyColor, skyLayerIndex)
                {
                    Unregistered = skyUnregisteredObjectIndices?.Contains(objectIndex) == true,
                    StartNodeNotProven = skyStartNodeNotProven
                }
                : null;
            if (objectPlacements != null)
            {
                if (!objectPlacements.TryGetValue(objectIndex, out var placements))
                {
                    continue;
                }

                // An object whose mesh has ONLY loader-invisible faces normally
                // contributes nothing — but when a TRG entity node places it,
                // the engine's item-flag force draws it as a semi-transparent
                // apparition. Emit those faces as a ghost at the entity
                // placements, behind a default-enabled per-object group.
                IReadOnlyList<PsxFace>? ghostFaces = null;
                var psxMesh = psxFile.Meshes[obj.MeshIndex];
                if (ghostOptions != null
                    && psxMesh.Faces.Count == 0
                    && psxMesh.InvisibleFaces.Count > 0
                    && placements.Any(static placement =>
                        placement.TriggerNodeIndex !=
                        PsxLevelObjectPlacementResolver.BankInstanceNodeIndex))
                {
                    if (!RegisterGhostVisibilityGroup(
                            document, ghostOptions, psxFile, objectIndex,
                            obj.MeshIndex, nodeNamePrefix))
                    {
                        continue;
                    }

                    ghostFaces = PsxGhostFaces.CreateForcedBlendFaces(psxMesh);
                }

                for (var placementIndex = 0; placementIndex < placements.Count; placementIndex++)
                {
                    var placement = placements[placementIndex];
                    // The engine only draws the forced-blend apparition at its
                    // entity (TRG node) placements; the bank's own env copy
                    // stays invisible.
                    if (ghostFaces != null
                        && placement.TriggerNodeIndex ==
                        PsxLevelObjectPlacementResolver.BankInstanceNodeIndex)
                    {
                        continue;
                    }

                    // The bank's own instance (and a sole placement of any kind)
                    // keeps the plain object name; trigger re-instances carry
                    // their node index so repeats stay distinguishable.
                    var nodeName = placements.Count == 1
                                   || placement.TriggerNodeIndex ==
                                   PsxLevelObjectPlacementResolver.BankInstanceNodeIndex
                        ? $"{nodeNamePrefix}_{objectIndex:D3}"
                        : $"{nodeNamePrefix}_{objectIndex:D3}_node_{placement.TriggerNodeIndex:D3}";
                    var firstNode = document.Nodes.Count;
                    PopulatePsxMeshNode(
                        document,
                        psxFile,
                        objectIndex,
                        obj.MeshIndex,
                        nodeName,
                        placement.Transform,
                        materialCache,
                        textureDims,
                        untexturedMaterial,
                        textures,
                        coplanarOverlays,
                        placedCoplanarOverlays,
                        placementIndex,
                        placedCoplanarGroupOffset,
                        semiTransparentLiftSteps,
                        semiTransparentLiftDirections,
                        engineLight,
                        sky,
                        ghostFaces,
                        context.ColourPulses,
                        context.EngineProfile.WibbleSineGate,
                        ghostFaces is null ? context.EngineProfile : null,
                        // A background layer is a new zero-filled item; a placed item's runtime bytes are not read.
                        isSky ? new PsxMeshObject() : null);
                    var kind = ghostFaces is null ? PsxNodeRangeKind.Object : PsxNodeRangeKind.Ghost;
                    context.Membership.Add(new PsxNodeRange(pass, isSky ? PsxNodeRangeKind.Sky : kind,
                        psxFile, sourceFileName, objectIndex, obj.MeshIndex,
                        placement.TriggerNodeIndex == PsxLevelObjectPlacementResolver.BankInstanceNodeIndex
                            ? null : placement.TriggerNodeIndex,
                        firstNode, document.Nodes.Count));
                }
            }
            else
            {
                var transform = Matrix4x4.CreateTranslation(
                    PsxMeshSemantics.ToGltfPosition(PsxMeshSemantics.GetObjectOffset(psxFile, obj)));
                var firstNode = document.Nodes.Count;
                PopulatePsxMeshNode(
                    document,
                    psxFile,
                    objectIndex,
                    obj.MeshIndex,
                    $"{nodeNamePrefix}_{objectIndex:D3}",
                    transform,
                    materialCache,
                    textureDims,
                    untexturedMaterial,
                    textures,
                    coplanarOverlays,
                    null,
                    null,
                    0,
                    semiTransparentLiftSteps,
                    semiTransparentLiftDirections,
                    engineLight,
                    sky,
                    colourPulses: context.ColourPulses,
                    wibbleSineGate: context.EngineProfile.WibbleSineGate,
                    orderingProfile: context.EngineProfile,
                    // The level geometry's item chain is its object table in place (M3DINIT.cpp:514-521).
                    orderingItem: isSky ? new PsxMeshObject() : pass == PsxNodePass.Geometry ? obj : null);
                context.Membership.Add(new PsxNodeRange(pass, isSky ? PsxNodeRangeKind.Sky : PsxNodeRangeKind.Object,
                    psxFile, sourceFileName, objectIndex, obj.MeshIndex, null, firstNode, document.Nodes.Count));
            }
        }

        PublishColourPulseTable(document, context.ColourPulses);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    /// <summary>
    ///     The object indices in emission order: sky layers in their paint rank, each taking the slot of a sky object, and
    ///     every other object in place. Node order is the native sky pass's draw order, and the game paints its
    ///     background layers in registration order (<see cref="PsxSkyDomeClassifier.Result" />); THPS1's skdown registers
    ///     object 1 before object 0.
    /// </summary>
    /// <param name="count">The file's object count.</param>
    /// <param name="sky">The sky objects, or null.</param>
    /// <param name="ranks">Each sky object's paint rank, or null.</param>
    /// <returns>Every object index once.</returns>
    private static int[] EmissionOrder(int count, IReadOnlySet<int>? sky, IReadOnlyDictionary<int, int>? ranks)
    {
        var order = Enumerable.Range(0, count).ToArray();
        if (sky is not { Count: > 1 } || ranks is null)
        {
            return order;
        }

        var slots = order.Where(sky.Contains).ToArray();
        var ranked = slots.OrderBy(index => ranks.TryGetValue(index, out var rank) ? rank : 0).ThenBy(static index => index)
            .ToArray();
        for (var slot = 0; slot < slots.Length; slot++)
        {
            order[slots[slot]] = ranked[slot];
        }

        return order;
    }

    /// <summary>
    ///     Publishes the document's channel table once. PopulatePsx runs several
    ///     times for a level (geometry, object bank, items), each adding to the
    ///     same table, so replace any earlier entry rather than appending.
    /// </summary>
    private static void PublishColourPulseTable(ModelDocument document, PsxColourPulseChannels channels)
    {
        if (!channels.HasChannels)
        {
            return;
        }

        document.NativeMetadata.RemoveAll(static metadata => metadata is PsxColourPulseTableMetadata);
        document.NativeMetadata.Add(new PsxColourPulseTableMetadata(channels.Channels));
    }

    private static void PopulatePsxMeshNode(
        ModelDocument document,
        PsxMeshFile psxFile,
        int objectIndex,
        int meshIndex,
        string nodeName,
        Matrix4x4 transform,
        Dictionary<PsxMaterialKey, int> materialCache,
        Dictionary<uint, (int Width, int Height)> textureDims,
        int untexturedMaterial,
        PsxFaceTextureBinding textures,
        IReadOnlyDictionary<PsxFaceInstanceKey, PsxCoplanarOverlayAssignment> coplanarOverlays,
        IReadOnlyDictionary<PsxPlacedFaceInstanceKey, PsxCoplanarOverlayAssignment>?
            placedCoplanarOverlays,
        int? placementIndex,
        int placedCoplanarGroupOffset,
        IReadOnlyDictionary<PsxFaceInstanceKey, int> semiTransparentLiftSteps,
        IReadOnlyDictionary<(int X, int Y, int Z), Vector3>? semiTransparentLiftDirections,
        PsxEngineLight? engineLight = null,
        PsxSkyRenderMetadata? sky = null,
        IReadOnlyList<PsxFace>? ghostFaces = null,
        PsxColourPulseChannels? colourPulses = null,
        int? wibbleSineGate = null,
        PsxEngineProfile? orderingProfile = null,
        PsxMeshObject? orderingItem = null)
    {
        var psxMesh = psxFile.Meshes[meshIndex];
        var emittedFaces = ghostFaces ?? psxMesh.Faces;
        if (emittedFaces.Count == 0)
        {
            return;
        }

        // Detected opaque coplanar overlays (decals authored directly on a
        // larger face) split into their own per-plane-group mesh: the PS1 wins
        // these by ordering-table draw order, so the overlay mesh carries
        // draw-order metadata (viewer renderOrder + Blender object offset)
        // while every vertex stays at its AUTHORED position. The pre-split
        // writer instead lifted overlay faces 0.25 units along their normal
        // inside the shared mesh, corrupting the geometry.
        // Sky domes carry a dual tag: a "sky__" prefix on the mesh AND node
        // name (the mesh name is what survives into the GLB / three.js object
        // names) plus PsxSkyRenderMetadata for the extras channel.
        var meshName = PsxGeometryHelpers.ResolvePsxMeshName(psxFile, meshIndex);
        var isSky = sky is not null;
        if (isSky)
        {
            meshName = $"sky__{meshName}";
            nodeName = $"sky__{nodeName}";
        }

        if (ghostFaces != null)
        {
            meshName = $"{meshName}__ghost";
        }

        var indexedFaces = emittedFaces
            .Select((face, faceIndex) => (Face: face, FaceIndex: faceIndex))
            .ToLookup(item => ResolveCoplanarAssignment(item.FaceIndex));

        (int GroupId, int DrawRank) ResolveCoplanarAssignment(int faceIndex)
        {
            // Intrinsic source-file classification is valid at every rigid
            // placement and therefore takes precedence over an assembled
            // level/bank observation for one instance.
            if (coplanarOverlays.TryGetValue(
                    new PsxFaceInstanceKey(objectIndex, faceIndex), out var intrinsic))
            {
                return (intrinsic.GroupId, intrinsic.DrawRank);
            }

            if (placementIndex is { } placedIndex
                && placedCoplanarOverlays?.TryGetValue(
                    new PsxPlacedFaceInstanceKey(objectIndex, placedIndex, faceIndex),
                    out var placed) == true)
            {
                return (
                    placed.GroupId + placedCoplanarGroupOffset,
                    placed.DrawRank);
            }

            return (GroupId: -1, DrawRank: 0);
        }

        var liftContext = new PsxMeshEmissionContext(
            objectIndex,
            semiTransparentLiftSteps,
            semiTransparentLiftDirections,
            PsxMeshSemantics.ToGltfPosition(
                PsxMeshSemantics.GetObjectOffset(psxFile, psxFile.Objects[objectIndex])),
            PsxNormalWelder.Build(psxMesh),
            PsxSpriteVertexResolver.TryCreate(psxMesh),
            transform,
            engineLight,
            colourPulses,
            wibbleSineGate);
        // Every drawn face's ordering-table inputs, beside the document; ghost apparitions are not recorded.
        var ordering = orderingProfile is null
            ? null
            : PsxOrderingFaceRecorder.TryCreate(document, orderingProfile, psxFile, psxMesh, orderingItem,
                liftContext.SpriteResolver is not null);

        // Semi-transparent faces split out of the shared mesh into per-face
        // nodes re-based on their own centroid (see EmitSemiTransparentFaceNodes)
        // — EXCEPT sky layers (drawn in the dedicated depth-cleared sky scene,
        // which has its own compositing), ghost apparitions, and sprite
        // billboard meshes (the viewer rotates the NODE about a shared anchor
        // axis; per-face nodes would scatter the quads).
        var splitSemiTransparent = !isSky
                                   && ghostFaces == null
                                   && liftContext.SpriteResolver?.BillboardMetadata == null;
        var baseFaces = indexedFaces[(-1, 0)];
        List<(PsxFace Face, int FaceIndex)>? semiTransparentFaces = null;
        if (splitSemiTransparent)
        {
            semiTransparentFaces = baseFaces
                .Where(static item => item.Face.IsSemiTransparent)
                .ToList();
            if (semiTransparentFaces.Count == 0)
            {
                semiTransparentFaces = null;
            }
            else
            {
                baseFaces = baseFaces.Where(static item => !item.Face.IsSemiTransparent);
            }
        }

        var mesh = BuildPsxFaceMesh(
            document, psxFile, psxMesh, meshName,
            baseFaces, materialCache, textureDims, untexturedMaterial, textures,
            liftContext, ordering);
        if (mesh != null)
        {
            if (isSky)
            {
                foreach (var primitive in mesh.Primitives)
                {
                    primitive.NativeMetadata.Add(sky!);
                }
            }

            ApplyAxialBillboardMetadata(mesh, liftContext.SpriteResolver);
            ModelDocumentGeometryAdapter.AddMeshNode(document, nodeName, mesh, transform);
        }

        // One mesh per (group, rank): mutually overlapping flagged faces carry
        // distinct ranks, so each rank needs its own DrawIndex and a stacked
        // separation offset (rank x one lift step). Rank 1 keeps the plain
        // __overlayNN name the viewer/Blender already know; deeper ranks add
        // an _rN suffix.
        foreach (var overlayGroup in indexedFaces.Where(static group => group.Key.GroupId >= 0)
                     .OrderBy(static group => group.Key))
        {
            var (groupId, drawRank) = overlayGroup.Key;
            var suffix = drawRank <= 1
                ? $"__overlay{groupId:D2}"
                : $"__overlay{groupId:D2}_r{drawRank}";
            var overlayMesh = BuildPsxFaceMesh(
                document, psxFile, psxMesh, meshName + suffix,
                overlayGroup, materialCache, textureDims, untexturedMaterial, textures,
                liftContext, ordering);
            if (overlayMesh == null)
            {
                continue;
            }

            var offset = ComputePsxOverlayLiftVector(
                psxFile.Version, psxMesh, overlayGroup, liftContext.SpriteResolver) * drawRank;
            foreach (var metadata in overlayMesh.Primitives.Select(static primitive => primitive.NativeMetadata))
            {
                if (isSky)
                {
                    metadata.Add(sky!);
                }

                metadata.Add(new MeshDrawOrderMetadata(
                    drawRank, drawRank, groupId, offset.X, offset.Y, offset.Z));
            }

            ApplyAxialBillboardMetadata(overlayMesh, liftContext.SpriteResolver);
            ModelDocumentGeometryAdapter.AddMeshNode(
                document, nodeName + suffix, overlayMesh, transform);
        }

        if (semiTransparentFaces != null)
        {
            EmitSemiTransparentFaceNodes(
                document, psxFile, psxMesh, meshName, nodeName, transform,
                semiTransparentFaces, materialCache, textureDims,
                untexturedMaterial, textures, liftContext, ordering);
        }
    }

    /// <summary>
    ///     One node per translucent source face lets viewers sort faces independently.
    ///     The THPS1 and THPS2 PlayStation park renderers use the farthest corner's
    ///     camera depth and a signed bias to select an ordering-table bucket.
    ///     Keep the original corners relative to the exported node origin so the
    ///     preview can sort them after camera movement. Portable viewers typically
    ///     sort the mesh bounds instead. Reverse insertion order matches the game's
    ///     within-object tie order for viewers that fall back to creation order.
    /// </summary>
    private static void EmitSemiTransparentFaceNodes(
        ModelDocument document,
        PsxMeshFile psxFile,
        PsxMesh psxMesh,
        string meshName,
        string nodeName,
        Matrix4x4 transform,
        List<(PsxFace Face, int FaceIndex)> semiTransparentFaces,
        Dictionary<PsxMaterialKey, int> materialCache,
        Dictionary<uint, (int Width, int Height)> textureDims,
        int untexturedMaterial,
        PsxFaceTextureBinding textures,
        PsxMeshEmissionContext liftContext,
        PsxOrderingFaceRecorder? ordering)
    {
        var depthBias = document.NativeSource is PsxNativeSource { ThpsPsxLevel: not null } source &&
                        ReferenceEquals(source.File, psxFile) && liftContext.SpriteResolver is null
            ? source.ParkDepthBias : null;
        var rawIndices = depthBias is null ? null : PsxParkOrderingFace.GetRawFaceIndices(psxMesh);
        for (var i = semiTransparentFaces.Count - 1; i >= 0; i--)
        {
            var item = semiTransparentFaces[i];
            var faceMesh = BuildPsxFaceMesh(
                document, psxFile, psxMesh, $"{meshName}__blend{item.FaceIndex:D3}",
                [item], materialCache, textureDims, untexturedMaterial, textures,
                liftContext, ordering);
            if (faceMesh == null)
            {
                continue;
            }

            // Round-trip provision: record the baked lift so a future GLB→PSX
            // importer can subtract it. Inert by design — the type implements
            // no draw-order interface, so neither the GLB node composition nor
            // the Blender importer re-applies it (see the record's remarks).
            var liftDirection = ComputePsxOverlayLiftVector(
                                    psxFile.Version, psxMesh, [item], liftContext.SpriteResolver) /
                                PsxOverlayFaceLift;
            foreach (var primitive in faceMesh.Primitives)
            {
                primitive.NativeMetadata.Add(new PsxSemiTransparentLiftMetadata(
                    liftContext.LiftStepsFor(item.FaceIndex),
                    liftDirection.X, liftDirection.Y, liftDirection.Z));
            }

            var centroid = RebaseMeshToCentroid(faceMesh);
            ordering?.Translate(faceMesh, -centroid);
            var objectIndex = liftContext.ObjectIndex;
            if (depthBias is not null && depthBias.TryGetBias(psxFile.Objects[objectIndex], item.Face.Flags, out var bias) &&
                PsxParkOrderingFace.FromSource(psxMesh, item.Face, centroid, bias, objectIndex,
                    rawIndices?[item.FaceIndex] ?? item.FaceIndex) is { } orderingFace)
            {
                faceMesh.NativeMetadata.Add(orderingFace);
            }
            ModelDocumentGeometryAdapter.AddMeshNode(
                document,
                $"{nodeName}__blend{item.FaceIndex:D3}",
                faceMesh,
                Matrix4x4.CreateTranslation(centroid) * transform);
        }
    }

    /// <summary>
    ///     Moves a mesh's vertex-position average into the node by re-basing
    ///     every vertex on it; returns the centroid (mesh-local, post-lift).
    ///     The compensating node translation preserves world geometry.
    /// </summary>
    private static Vector3 RebaseMeshToCentroid(ModelMesh mesh)
    {
        var sum = Vector3.Zero;
        var count = 0;
        foreach (var vertex in mesh.Primitives.SelectMany(static primitive => primitive.Vertices))
        {
            sum += vertex.Position;
            count++;
        }

        if (count == 0)
        {
            return Vector3.Zero;
        }

        var centroid = sum / count;
        foreach (var vertices in mesh.Primitives.Select(static primitive => primitive.Vertices))
        {
            for (var i = 0; i < vertices.Length; i++)
            {
                vertices[i] = vertices[i] with { Position = vertices[i].Position - centroid };
            }
        }

        // A sprite corner's anchor and mate are positions of the same mesh.
        PsxSpriteCornerRecorder.Translate(mesh, -centroid);
        return centroid;
    }

    /// <summary>
    ///     Tags every primitive of a sprite mesh with its rotation-axis
    ///     descriptor so live consumers (viewer, Blender) can re-face the baked
    ///     quad per frame. No-op for normal meshes and for the (corpus-absent)
    ///     case of sprite quads without one shared axis line.
    /// </summary>
    private static void ApplyAxialBillboardMetadata(
        ModelMesh mesh, PsxSpriteVertexResolver? spriteResolver)
    {
        if (spriteResolver?.BillboardMetadata is not { } billboard)
        {
            return;
        }

        foreach (var primitive in mesh.Primitives)
        {
            primitive.NativeMetadata.Add(billboard);
        }
    }

    /// <summary>
    ///     Appends the per-object visibility group for a ghost-emitted object
    ///     and returns the selected state. Labelled with the resolved mesh name
    ///     when the hash resolves, otherwise the object's node name tagged as a
    ///     hidden apparition.
    ///     DEFAULT-OFF (2026-08-02). The apparition is a transient runtime state,
    ///     not how the level looks: these meshes are the invisible (bit7) class,
    ///     and the entities placing them are triggers. l1a2's Watcher head
    ///     (0xD7833D12) is placed by BADDY/PLATFORM node 100 whose entire script
    ///     is V_MODEL_CHECKSUM, C_WAIT_FOR_COLLISION, C_SEND_PULSE_TO_LINKS_B,
    ///     C_DIE_QUIETLY — it waits to be touched and then removes itself. The
    ///     forced-blend apparition is real (item flag 0x800), so the geometry is
    ///     still exported and one checkbox restores it, but showing it by default
    ///     misrepresents the level (user-verified: l1a2 reads correctly with the
    ///     group off and wrong with it on).
    /// </summary>
    private static bool RegisterGhostVisibilityGroup(
        ModelDocument document,
        PsxGhostEmissionOptions options,
        PsxMeshFile psxFile,
        int objectIndex,
        int meshIndex,
        string nodeNamePrefix)
    {
        var id = $"psx.ghost.{options.AssetHash:X8}.{objectIndex:D3}";
        var enabled = options.VisibilityOverrides != null
                      && options.VisibilityOverrides.TryGetValue(id, out var selected)
                      && selected;
        var nameHash = meshIndex < psxFile.MeshNameHashes.Length
            ? psxFile.MeshNameHashes[meshIndex]
            : 0u;
        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = id,
            Label = QbKey.QbKey.TryResolve(nameHash)
                    ?? $"{nodeNamePrefix}_{objectIndex:D3} (hidden apparition)",
            DefaultEnabled = false,
            IsEnabled = enabled,
            Source = ModelVisibilityGroupSource.HiddenApparition,
            SourceReference =
                $"invisible-class mesh {meshIndex} (hash 0x{nameHash:X8}) " +
                "forced blended at its TRG entity placement"
        });
        return enabled;
    }

    private static ModelMesh? BuildPsxFaceMesh(
        ModelDocument document,
        PsxMeshFile psxFile,
        PsxMesh psxMesh,
        string meshName,
        IEnumerable<(PsxFace Face, int FaceIndex)> faces,
        Dictionary<PsxMaterialKey, int> materialCache,
        Dictionary<uint, (int Width, int Height)> textureDims,
        int untexturedMaterial,
        PsxFaceTextureBinding textures,
        PsxMeshEmissionContext liftContext,
        PsxOrderingFaceRecorder? ordering = null)
    {
        var mesh = new ModelMesh { Name = meshName };
        // The source property may scan raw faces; retain its result outside corner emission.
        bool? sourceDynamicLighting = psxFile.Version == 6 ? psxMesh.UsesDynamicLighting : null;
        foreach (var group in faces.GroupBy(item => textures.MaterialKey(item.Face)))
        {
            // A missing texture identifier still carries real primitive render
            // state. THPS1 skware has untextured ABR1 planes; collapsing them into
            // the opaque fallback material makes those planes solid in glTF.
            var materialIndex = group.Key is { TextureId: null, SemiTransparent: false, DoubleSided: false }
                ? untexturedMaterial
                : PsxGeometryHelpers.GetOrCreatePsxMaterial(
                    document,
                    group.Key,
                    textures.Resolver,
                    textureDims,
                    materialCache);

            var texDims = group.Key.TextureId is { } textureId && textureDims.TryGetValue(textureId, out var dims)
                ? dims
                : (Width: 256, Height: 256);
            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            var spriteCorners = PsxSpriteCornerRecorder.TryCreate(psxFile, liftContext.ObjectIndex,
                liftContext.SpriteResolver);
            // Which emitted triangles are halves of one quad, for the N-Gage level route (PsxPacketQuadTable).
            var quadHalves = new List<byte>();
            foreach (var item in group)
            {
                var emittedIndices = indices.Count;
                AddPsxFace(
                    vertices,
                    indices,
                    psxFile.Version,
                    psxMesh,
                    item.Face,
                    group.Key.TextureId is not null,
                    psxFile.GouraudPalette,
                    texDims,
                    liftContext.LiftPlanFor(item.FaceIndex),
                    liftContext.NormalWelder,
                    liftContext.EngineLight,
                    liftContext.LightBasis,
                    liftContext.SpriteResolver,
                    liftContext.ColourPulses,
                    psxFile, sourceDynamicLighting,
                    liftContext.WibbleSineGate,
                    spriteCorners);
                ordering?.RecordFace(item.Face, item.FaceIndex, (indices.Count - emittedIndices) / 3);
                PsxPacketQuadTable.Record(quadHalves, item.Face.IsQuad, (indices.Count - emittedIndices) / 3);
            }

            var emitted = ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{materialIndex:D3}", materialIndex,
                vertices, indices);
            ordering?.Attach(emitted);
            (document.NativeSource as PsxNativeSource)?.PacketQuads.Attach(emitted, quadHalves);

            // Tagging here covers every caller at once — the base mesh, each
            // coplanar overlay group and rank, the per-face semi-transparent
            // nodes, and ghost apparitions all build through this method.
            var pulsed = vertices.Count(static vertex => vertex.ColourPulseChannel > 0);
            if (pulsed > 0)
            {
                mesh.Primitives[^1].NativeMetadata.Add(new PsxColourPulseMetadata(pulsed));
            }

            // What each corner of a v4 sprite primitive is expanded from, for the native packet route.
            spriteCorners?.Attach(emitted);
        }

        return mesh.Primitives.Count > 0 ? mesh : null;
    }

    /// <summary>
    ///     The separation vector the Blender importer applies at object level to
    ///     an overlay group — the old baked lift's direction (outward geometric
    ///     normal of the first emitted face; the group is coplanar by
    ///     construction) times the old lift magnitude.
    /// </summary>
    private static Vector3 ComputePsxOverlayLiftVector(
        ushort version,
        PsxMesh psxMesh,
        IEnumerable<(PsxFace Face, int FaceIndex)> faces,
        PsxSpriteVertexResolver? spriteResolver = null)
    {
        foreach (var (face, _) in faces)
        {
            var v0 = MakePsxVertex(version, psxMesh, face, 0, Vector4.One, null, (256, 256),
                spriteResolver: spriteResolver);
            var v1 = MakePsxVertex(version, psxMesh, face, 1, Vector4.One, null, (256, 256),
                spriteResolver: spriteResolver);
            var v2 = MakePsxVertex(version, psxMesh, face, 2, Vector4.One, null, (256, 256),
                spriteResolver: spriteResolver);
            var geometricNormal = Vector3.Cross(
                v2.Position - v0.Position, v1.Position - v0.Position);
            var lengthSquared = geometricNormal.LengthSquared();
            if (lengthSquared <= 1e-12f)
            {
                continue;
            }

            return geometricNormal / MathF.Sqrt(lengthSquared) * PsxOverlayFaceLift;
        }

        return Vector3.Zero;
    }

    /// <summary>Emits one face's triangles with their colours, PS1 packet attributes and semi-transparent lift.</summary>
    /// <param name="bindsTexture">
    ///     Whether the face's material names a texture (checksum 0 included); a semi-transparent face that names none
    ///     is drawn as its untextured blend stand-in.
    /// </param>
    /// <param name="wibbleSineGate">The import's wibble sine gate, which decides the corners' wibble amplitudes.</param>
    /// <param name="spriteCorners">Records what each emitted vertex of a v4 sprite mesh is expanded from, or null.</param>
    private static void AddPsxFace(
        List<ModelVertex> vertices,
        List<int> indices,
        ushort version,
        PsxMesh mesh,
        PsxFace face,
        bool bindsTexture,
        Vector4[]? gouraudPalette,
        (int Width, int Height) texDims,
        PsxFaceLiftPlan liftPlan,
        PsxNormalWelder? normalWelder,
        PsxEngineLight? engineLight,
        Matrix4x4 lightBasis,
        PsxSpriteVertexResolver? spriteResolver = null,
        PsxColourPulseChannels? colourPulses = null,
        PsxMeshFile? psxFile = null,
        bool? sourceDynamicLighting = null,
        int? wibbleSineGate = null,
        PsxSpriteCornerRecorder? spriteCorners = null)
    {
        var isPs1 = version != 0x06;
        // A PS1 face with flag 0x0004 is drawn lit, per FACE: ProcessPolys
        // multiplies the face's authored colour by the light GetDynamicLighting
        // stored for its normal, in the item's world-fixed light. The product
        // is the packet colour, so the PS1 path draws it with no light state
        // of its own. v6 keeps the neutral rule (the PC renderer's dynamic path
        // is approximated by viewer lighting there).
        var bakeEngineLight = isPs1 && engineLight != null && PsxEngineLightBake.IsLit(face);
        var authored = bakeEngineLight
            ? PsxEngineLightBake.LightFace(version, mesh, face, gouraudPalette, engineLight!, lightBasis)
            : PsxGeometryHelpers.ComputePsxFaceColors(version, mesh, face, gouraudPalette);
        // A lit face that lights each corner from its own normal is drawn
        // Gouraud-shaded even when its authored colour is flat.
        var perCornerLight = bakeEngineLight && PsxEngineLightBake.UsesCornerNormals(face);
        var (c0, c1, c2, c3) = authored;
        c0 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c0);
        c1 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c1);
        c2 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c2);
        c3 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c3);

        var isPs1TexturedModulation = isPs1 && face.IsTextured;
        // Always emit the PS1 packet; a lit face's packet carries its lit
        // colour. Gating the packet on the lit state (added
        // 2026-07-29) made an all-lit file emit NO packet at all, which
        // downgrades the vertex type and strips both _PSX_COLOR_0 and
        // COLOR_1 from the GLB — silently switching off the viewer's
        // PS1-fidelity path for exactly the files it matters most on.
        var emitPacket = isPs1;
        // A semi-transparent primitive whose material names no texture has just
        // been converted into an untextured display proxy. Every other textured
        // PS1 colour is still in the native 128-neutral modulation domain at
        // this point, a face bound to checksum 0 included.
        var packetUsesTexturedScale = face.IsTextured && (bindsTexture || !face.IsSemiTransparent);
        Vector4? p0 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c0, packetUsesTexturedScale)
            : null;
        Vector4? p1 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c1, packetUsesTexturedScale)
            : null;
        Vector4? p2 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c2, packetUsesTexturedScale)
            : null;
        Vector4? p3 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c3, packetUsesTexturedScale)
            : null;
        c0 = PsxGeometryHelpers.DisplayRgbToLinear(c0, isPs1TexturedModulation);
        c1 = PsxGeometryHelpers.DisplayRgbToLinear(c1, isPs1TexturedModulation);
        c2 = PsxGeometryHelpers.DisplayRgbToLinear(c2, isPs1TexturedModulation);
        c3 = PsxGeometryHelpers.DisplayRgbToLinear(c3, isPs1TexturedModulation);

        // A pulsed corner animates a palette entry. Suppress it wherever the
        // palette is not what the corner's colour came from alone: a baked
        // engine light multiplies it by a light the pulse does not carry, and
        // the v6 neutralize branch discards it.
        // Pass the colour each corner will actually store so the builder can
        // verify its own frame 0 against it and decline the channel otherwise.
        var (k0, k1, k2, k3) = ResolveColourPulseChannels(
            colourPulses, psxFile, mesh, face, version, bakeEngineLight,
            version == 0x06 || !face.IsTextured,
            emitPacket,
            isPs1TexturedModulation,
            face.IsSemiTransparent && !bindsTexture,
            (p0 ?? c0, p1 ?? c1, p2 ?? c2, p3 ?? c3));

        // The lit colour is the packet colour, so a lit face keeps its blend
        // equation like any other.
        var blendRate = PsxGeometryHelpers.AuthoredUntexturedBlendRate(isPs1, false, face, gouraudPalette);
        if (blendRate.HasValue)
        {
            (p0, p1, p2, p3) = authored;
        }

        var v0 = MakePsxVertex(version, mesh, face, 0, c0, p0, texDims, normalWelder, spriteResolver, k0, sourceDynamicLighting, blendRate,
            packetUsesTexturedScale, perCornerLight, wibbleSineGate);
        var v1 = MakePsxVertex(version, mesh, face, 1, c1, p1, texDims, normalWelder, spriteResolver, k1, sourceDynamicLighting, blendRate,
            packetUsesTexturedScale, perCornerLight, wibbleSineGate);
        var v2 = MakePsxVertex(version, mesh, face, 2, c2, p2, texDims, normalWelder, spriteResolver, k2, sourceDynamicLighting, blendRate,
            packetUsesTexturedScale, perCornerLight, wibbleSineGate);
        var v3 = face.IsQuad
            ? MakePsxVertex(version, mesh, face, 3, c3, p3, texDims, normalWelder, spriteResolver, k3, sourceDynamicLighting, blendRate,
                packetUsesTexturedScale, perCornerLight, wibbleSineGate)
            : default;
        // A lit corner whose entry pulses keeps its pulse and stored light for the packet route alone.
        if (bakeEngineLight && colourPulses != null)
        {
            var lit = PsxLitColourPulse.Resolve(psxFile, mesh, face, engineLight!, lightBasis);
            v0 = v0 with { PsxLitPulse = lit.C0 };
            v1 = v1 with { PsxLitPulse = lit.C1 };
            v2 = v2 with { PsxLitPulse = lit.C2 };
            v3 = face.IsQuad ? v3 with { PsxLitPulse = lit.C3 } : v3;
        }

        if (face.IsSemiTransparent)
        {
            // Geometric normal of the emitted CCW triangle (v0, v2, v1) —
            // outward per the winding convention below — so semi-transparent
            // shadows/glass lift away from the surface they overlay. Detected
            // OPAQUE coplanar overlays no longer lift: they split into their
            // own draw-order-metadata mesh (see PopulatePsxMeshNode). Each
            // corner lifts along the POSITION-AVERAGED normal of the mesh's
            // semi-transparent faces, not this face's own normal: a per-face
            // direction tears curved connected surfaces apart at shared edges
            // (Spider-Man's all-semi-transparent webdome cracked open at every
            // seam), while averaged directions move shared positions together
            // and reduce to the face normal on flat decals. A stacked animated
            // layer over a static one lifts extra steps (FindSemiTransparentLayerSteps).
            var geometricNormal = Vector3.Cross(
                v2.Position - v0.Position, v1.Position - v0.Position);
            var lengthSquared = geometricNormal.LengthSquared();
            if (lengthSquared > 1e-12f)
            {
                var direction = geometricNormal / MathF.Sqrt(lengthSquared);
                var magnitude = PsxOverlayFaceLift * Math.Max(liftPlan.Steps, 1);
                var directions = liftPlan.Directions;
                var offset = liftPlan.AuthoredOffset;
                v0 = LiftVertex(v0, direction, magnitude, directions, offset);
                v1 = LiftVertex(v1, direction, magnitude, directions, offset);
                v2 = LiftVertex(v2, direction, magnitude, directions, offset);
                if (face.IsQuad)
                {
                    v3 = LiftVertex(v3, direction, magnitude, directions, offset);
                }
            }
        }

        // glTF front faces are CCW; PSX slot order is CW under the (X,-Y,-Z)
        // handedness map, so emit reversed to make winding agree with the
        // stored (outward) normals, as established by the historical corpus
        // analysis and pinned by the PSX geometry regression tests.
        var emitted = vertices.Count;
        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, v0, v2, v1);
        spriteCorners?.RecordTriangle(face, vertices.Count - emitted, 0, 2, 1);

        if (face.IsQuad)
        {
            emitted = vertices.Count;
            ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, v1, v2, v3);
            spriteCorners?.RecordTriangle(face, vertices.Count - emitted, 1, 2, 3);
        }
    }

    private static ModelVertex LiftVertex(
        ModelVertex vertex,
        Vector3 faceDirection,
        float magnitude,
        IReadOnlyDictionary<(int X, int Y, int Z), Vector3>? liftDirections,
        Vector3 authoredOffset)
    {
        var direction = liftDirections != null &&
                        liftDirections.TryGetValue(
                            QuantizeLiftPosition(vertex.Position + authoredOffset), out var averaged)
            ? averaged
            : faceDirection;
        return vertex with { Position = vertex.Position + direction * magnitude };
    }

    /// <summary>
    ///     Position-keyed average of the outward geometric normals of the
    ///     FILE's semi-transparent faces, in authored-world space, so
    ///     coincident corners of adjacent lifted faces translate together
    ///     instead of tearing along shared edges — including corners shared
    ///     BETWEEN objects (webdome3/firedome build their domes from one ring
    ///     object per band; a per-mesh map left a horizontal crack at every
    ///     band boundary). Positions quantize to 1/64 unit — far below the
    ///     ~0.44 authoring grid step, so only truly coincident corners merge.
    ///     An average that cancels to zero (opposing sheets sharing an edge)
    ///     falls back to the per-face direction at lift time.
    /// </summary>
    private static Dictionary<(int X, int Y, int Z), Vector3>? BuildSemiTransparentLiftDirections(
        PsxMeshFile psxFile)
    {
        Dictionary<(int X, int Y, int Z), Vector3>? sums = null;
        foreach (var obj in psxFile.Objects)
        {
            if (obj.MeshIndex >= psxFile.Meshes.Count)
            {
                continue;
            }

            var mesh = psxFile.Meshes[obj.MeshIndex];
            var offset = PsxMeshSemantics.ToGltfPosition(
                PsxMeshSemantics.GetObjectOffset(psxFile, obj));
            foreach (var face in mesh.Faces)
            {
                if (!face.IsSemiTransparent)
                {
                    continue;
                }

                var count = face.IsQuad ? 4 : 3;
                var points = new Vector3[count];
                var valid = true;
                for (var slot = 0; slot < count; slot++)
                {
                    var vertexIndex = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
                    if (vertexIndex >= mesh.Vertices.Count)
                    {
                        valid = false;
                        break;
                    }

                    var vertex = mesh.Vertices[(int)vertexIndex];
                    points[slot] = new Vector3(vertex.X, -vertex.Y, -vertex.Z) + offset;
                }

                if (!valid)
                {
                    continue;
                }

                // Same winding as the emitted (v0, v2, v1) triangle in AddPsxFace.
                var normal = Vector3.Cross(points[2] - points[0], points[1] - points[0]);
                var lengthSquared = normal.LengthSquared();
                if (lengthSquared <= 1e-12f)
                {
                    continue;
                }

                normal /= MathF.Sqrt(lengthSquared);
                sums ??= [];
                for (var slot = 0; slot < count; slot++)
                {
                    var key = QuantizeLiftPosition(points[slot]);
                    sums[key] = sums.TryGetValue(key, out var sum) ? sum + normal : normal;
                }
            }
        }

        if (sums == null)
        {
            return null;
        }

        Dictionary<(int X, int Y, int Z), Vector3>? directions = null;
        foreach (var (key, sum) in sums)
        {
            var lengthSquared = sum.LengthSquared();
            if (lengthSquared <= 1e-12f)
            {
                continue;
            }

            directions ??= [];
            directions[key] = sum / MathF.Sqrt(lengthSquared);
        }

        return directions;
    }

    private static (int X, int Y, int Z) QuantizeLiftPosition(Vector3 position)
    {
        return ((int)MathF.Round(position.X * 64f),
            (int)MathF.Round(position.Y * 64f),
            (int)MathF.Round(position.Z * 64f));
    }

    /// <summary>
    ///     The four per-corner pulse channels for a face, or all zero when this
    ///     face's colour does not come from the animated palette.
    /// </summary>
    private static (int C0, int C1, int C2, int C3) ResolveColourPulseChannels(
        PsxColourPulseChannels? colourPulses,
        PsxMeshFile? psxFile,
        PsxMesh mesh,
        PsxFace face,
        ushort version,
        bool bakedLight,
        bool usesDisplayRgb,
        bool emitPacket,
        bool ps1TexturedModulation,
        bool untexturedStandIn,
        (Vector4 C0, Vector4 C1, Vector4 C2, Vector4 C3) exported)
    {
        if (colourPulses == null || psxFile == null || !face.IsGouraud)
        {
            return (0, 0, 0, 0);
        }

        // An engine-lit face never takes its colour from the palette alone: with
        // a rig the colour is the palette entry times the baked light, without
        // one the game still multiplies it by a light the pulse does not carry,
        // and the v6 path neutralizes it to white. Animating the palette entry
        // there would pulse a colour the exporter never wrote.
        if (bakedLight || PsxGeometryHelpers.IsEngineLitFace(version, mesh, face))
        {
            return (0, 0, 0, 0);
        }

        int Resolve(byte paletteIndex, Vector4 exportedColor)
        {
            return colourPulses.Resolve(
                psxFile, face, paletteIndex, usesDisplayRgb, emitPacket, ps1TexturedModulation, untexturedStandIn,
                exportedColor);
        }

        var c0 = Resolve(face.R, exported.C0);
        return (
            c0,
            Resolve(face.G, exported.C1),
            Resolve(face.B, exported.C2),
            face.IsQuad ? Resolve(face.Mode, exported.C3) : c0);
    }

    private static ModelVertex MakePsxVertex(
        ushort version,
        PsxMesh mesh,
        PsxFace face,
        int slot,
        Vector4 color,
        Vector4? psxPacketColor,
        (int Width, int Height) texDims,
        PsxNormalWelder? normalWelder = null,
        PsxSpriteVertexResolver? spriteResolver = null,
        int colourPulseChannel = 0,
        bool? sourceDynamicLighting = null,
        byte? untexturedBlendRate = null,
        bool texturedPacket = false,
        bool perCornerLight = false,
        int? wibbleSineGate = null)
    {
        var vertexIndex = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
        var psxPrimitiveFlags = Vector3.Zero;
        if (psxPacketColor.HasValue)
        {
            // The packet is textured exactly when its colour is in the textured
            // 128-neutral domain (AddPsxFace's packetUsesTexturedScale).
            var texturedFlag = texturedPacket ? 1f : 0f;
            var gouraudFlag = face.IsGouraud || perCornerLight ? 1f : 0f;
            psxPrimitiveFlags = new Vector3(texturedFlag, gouraudFlag, 1f);
        }
        else if (colourPulseChannel > 0)
        {
            // v6 emits no PS1 packet. Keep that path explicitly packet-invalid
            // (Z = 0) while retaining the authored Gouraud fact; COLOR_1.W
            // carries the pulse channel independently.
            psxPrimitiveFlags = new Vector3(0f, 1f, 0f);
        }

        if (vertexIndex >= mesh.Vertices.Count)
        {
            return new ModelVertex(Vector3.Zero, Vector3.UnitY, color, Vector2.Zero)
            {
                PsxDynamicLighting = sourceDynamicLighting,
                PsxPacketColor = psxPacketColor,
                PsxUntexturedBlendRate = untexturedBlendRate,
                PsxPrimitiveFlags = psxPrimitiveFlags,
                ColourPulseChannel = colourPulseChannel
            };
        }

        var nativeVertex = mesh.Vertices[(int)vertexIndex];
        var texCoord = face.GetTextureCoordinate(slot);
        // Sprite vertices (type bit4) store anchor/mate byte offsets, not a
        // position — resolve the billboard corner instead of emitting the raw
        // fields as coordinates (the "thin sliver" leaves/antennas bug).
        var position = spriteResolver != null
                       && spriteResolver.TryResolvePosition(vertexIndex, out var spriteCorner)
            ? spriteCorner
            : new Vector3(nativeVertex.X, -nativeVertex.Y, -nativeVertex.Z);
        var normal = PsxGeometryHelpers.ComputePsxVertexNormal(mesh, face, vertexIndex);
        if (normalWelder != null)
        {
            normal = normalWelder.Resolve(position, normal);
        }

        return new ModelVertex(
            position,
            normal,
            color,
            PsxGeometryHelpers.ComputePsxTextureUv(version, face, texCoord.U, texCoord.V, texDims.Width,
                texDims.Height))
        {
            PsxDynamicLighting = sourceDynamicLighting,
            PsxPacketColor = psxPacketColor,
            PsxUntexturedBlendRate = untexturedBlendRate,
            PsxPrimitiveFlags = psxPrimitiveFlags,
            TextureWibble = ModelTextureWibble.FromFace(version, face, slot, texDims, wibbleSineGate),
            ColourPulseChannel = colourPulseChannel
        };
    }

    /// <summary>
    ///     Per-face inputs for the semi-transparent lift: how many steps this
    ///     face rises, the file's position-averaged directions, and the object
    ///     offset that keys into them.
    /// </summary>
    private readonly record struct PsxFaceLiftPlan(
        int Steps,
        IReadOnlyDictionary<(int X, int Y, int Z), Vector3>? Directions,
        Vector3 AuthoredOffset);

    /// <summary>
    ///     Per-node bundle of face-emission inputs: which semi-transparent
    ///     faces get extra stacked-layer lift steps (keyed by this node's
    ///     object index), the file's authored-world-space position-averaged
    ///     lift directions plus this object's authored offset to key into
    ///     them, and the normal welder for meshes without per-vertex normals.
    /// </summary>
    private sealed class PsxMeshEmissionContext(
        int objectIndex,
        IReadOnlyDictionary<PsxFaceInstanceKey, int> stepsByFace,
        IReadOnlyDictionary<(int X, int Y, int Z), Vector3>? directions,
        Vector3 authoredOffset,
        PsxNormalWelder? normalWelder,
        PsxSpriteVertexResolver? spriteResolver,
        Matrix4x4 lightBasis,
        PsxEngineLight? engineLight = null,
        PsxColourPulseChannels? colourPulses = null,
        int? wibbleSineGate = null)
    {
        internal int ObjectIndex => objectIndex;
        internal PsxEngineLight? EngineLight => engineLight;

        /// <summary>The import's wibble sine gate (<see cref="PsxEngineProfile.WibbleSineGate" />).</summary>
        internal int? WibbleSineGate => wibbleSineGate;

        /// <summary>The node's placement, whose rotation turns the model's normals into the world-fixed light.</summary>
        internal Matrix4x4 LightBasis => lightBasis;

        /// <summary>
        ///     Document-scoped colour-pulse channel table, or null when pulses
        ///     are not being animated for this document.
        /// </summary>
        internal PsxColourPulseChannels? ColourPulses => colourPulses;

        internal PsxNormalWelder? NormalWelder => normalWelder;

        internal PsxSpriteVertexResolver? SpriteResolver => spriteResolver;

        /// <summary>Everything the lift needs for one face.</summary>
        internal PsxFaceLiftPlan LiftPlanFor(int faceIndex)
        {
            return new PsxFaceLiftPlan(LiftStepsFor(faceIndex), directions, authoredOffset);
        }

        internal int LiftStepsFor(int faceIndex)
        {
            return stepsByFace.GetValueOrDefault(new PsxFaceInstanceKey(objectIndex, faceIndex), 1);
        }
    }

    internal sealed class PsxGeometryWriterContext
    {
        // Level geometry and object regions are loaded into one runtime hash
        // namespace. Share their material cache so an identical native
        // texture/render-state tuple remains one material in the assembled
        // document, just as it is in the game.
        internal Dictionary<uint, (int Width, int Height)> TextureDimensions { get; } = [];

        internal Dictionary<PsxMaterialKey, int> Materials { get; } = [];

        internal int? UntexturedMaterialIndex { get; set; }

        /// <summary>
        ///     Colour-pulse channels for the whole document. Document scope is
        ///     required, not just cheaper: a level merges the _g geometry, the
        ///     _o object bank and items.psx, each with its own palette, so
        ///     channel indices have to be unique across all of them.
        /// </summary>
        internal PsxColourPulseChannels ColourPulses { get; } = new();

        /// <summary>
        ///     A named engine light rig to bake into lit faces, or null.
        ///     Static items are lit without it when the game's executable
        ///     carries the default rig: they take
        ///     <see cref="PsxEngineLight.ForStaticItems" />, the rig the game
        ///     gives an object it creates, and a named rig replaces it.
        ///     Characters are lit only when a rig is named: their rig belongs to
        ///     the game object that owns them, and the file cannot tell an FE
        ///     prop from an in-level character — spidey 372/372 and blackcat
        ///     338/338 are fully lit, so a fixed choice would bake the wrong
        ///     light into the main characters.
        /// </summary>
        internal PsxEngineLight? EngineLight { get; init; }

        /// <summary>
        ///     The engine facts of the game's executable, shared by every file
        ///     the import draws (level, object bank, items, sky and traffic):
        ///     the wibble sine gate and whether static items take the default
        ///     rig. <see cref="PsxEngineProfile.Unknown" /> keeps the stored
        ///     wibble bytes and the authored colour of lit faces.
        /// </summary>
        internal PsxEngineProfile EngineProfile { get; init; } = PsxEngineProfile.Unknown;

        /// <summary>
        ///     The node ranges every writer call of this import emits, shared
        ///     with the document's <see cref="PsxNativeSource.NodeMembership" />.
        /// </summary>
        internal PsxNodeMembership Membership { get; init; } = new();

        internal RollbackPoint CaptureRollbackPoint()
        {
            return new RollbackPoint(
                TextureDimensions.ToArray(),
                Materials.ToArray(),
                UntexturedMaterialIndex,
                ColourPulses.Count,
                Membership.Count);
        }

        internal void Restore(RollbackPoint rollbackPoint)
        {
            TextureDimensions.Clear();
            foreach (var pair in rollbackPoint.TextureDimensions)
            {
                TextureDimensions.Add(pair.Key, pair.Value);
            }

            Materials.Clear();
            foreach (var pair in rollbackPoint.Materials)
            {
                Materials.Add(pair.Key, pair.Value);
            }

            UntexturedMaterialIndex = rollbackPoint.UntexturedMaterialIndex;
            ColourPulses.Truncate(rollbackPoint.ColourPulseCount);
            Membership.Truncate(rollbackPoint.MembershipCount);
        }

        internal readonly record struct RollbackPoint(
            KeyValuePair<uint, (int Width, int Height)>[] TextureDimensions,
            KeyValuePair<PsxMaterialKey, int>[] Materials,
            int? UntexturedMaterialIndex,
            int ColourPulseCount,
            int MembershipCount);
    }
}
