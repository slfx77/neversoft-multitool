using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Existing WorldZone compatibility projection, isolated from source-preserving preparation.</summary>
internal static class Ps2WorldzoneCompatibility
{
    internal static void PopulatePs2WorldzoneLeaves(
        ModelDocument document,
        Ps2GeomScene scene,
        string mdlName,
        List<(Vector3 Position, Quaternion Rotation)> placements,
        Func<Ps2GeomLeaf, string?> leafExclusion,
        Dictionary<Ps2WorldzoneMaterialWriter.Ps2WorldzoneMaterialKey, int> materialCache,
        MeshChecksumTextureResolver? textureProvider,
        Ps2TexaTextureResolver? texaTextureProvider,
        Ps2Tex0ChecksumResolver? tex0Resolver,
        float coordinateScale,
        string space,
        Ps2GeomDebugCollector? debugCollector = null,
        Func<ulong, uint, Ps2GeomTextureResolution>? debugTex0Resolver = null,
        Func<Ps2GeomLeaf, Ps2WorldzoneNodeGates?>? gateResolver = null,
        Func<Ps2GeomLeaf, uint?>? sectorColour = null)
    {
        var instances = placements.Count > 0
            ? placements
            : [(Vector3.Zero, Quaternion.Identity)];
        var orderedLeaves = Ps2GeomRenderSemantics.OrderWorldzoneLeavesForDraw(scene.Leaves);
        var sourceTextureProvider =
            Ps2WorldzoneMaterialWriter.ResolvePs2TexaAwareProvider(textureProvider, texaTextureProvider);
        var syntheticTextures = new Dictionary<uint, byte[]>();
        Ps2TexaTextureResolver? effectiveTexaTextureProvider = sourceTextureProvider == null
            ? null
            : (checksum, texa) => syntheticTextures.TryGetValue(checksum, out var syntheticPng)
                ? syntheticPng
                : sourceTextureProvider(checksum, texa);
        var destinationAlphaMasks = Ps2GeomDestinationAlphaSynthesis.BuildMaskCandidates(
            orderedLeaves,
            sourceTextureProvider,
            tex0Resolver,
            leaf => leafExclusion(leaf) == null);
        var maskedLayers = new Ps2GeomMaskedLayers([.. orderedLeaves.Select(static item => item.Leaf).Where(leaf => leafExclusion(leaf) == null)],
            sourceTextureProvider, tex0Resolver);
        var recentAlphaMasks = new Dictionary<Ps2DestinationAlphaLeafGeometryKey, Ps2DestinationAlphaMaskCandidate>();
        var overlapGroupIds = new Dictionary<Ps2DestinationAlphaLeafGeometryKey, int>();
        var drawnShapes = new Dictionary<Ps2DestinationAlphaLeafGeometryKey, List<(Ps2Vertex[] Vertices, Vector3 Separation)>>();
        var overlapPassCounters = new Dictionary<Ps2DestinationAlphaLeafGeometryKey, int>();

        var isLevel = space == "world" && Ps2LevelMdlParser.IsLevelMdl(scene.MdlPreamble);

        // Rejections are logged only for leaves this pass OWNS by space — the
        // world/local passes each see every leaf and filter the other space
        // out, so logging unconditionally would record every leaf as
        // "filtered" once per pass.
        Func<Ps2GeomLeaf, bool> ownsLeaf = space switch
        {
            "world" => static leaf => !leaf.IsLocalSpace,
            "local" => static leaf => leaf.IsLocalSpace,
            _ => static _ => true
        };

        foreach (var drawItem in document.Counted(orderedLeaves, item => ownsLeaf(item.Leaf)))
        {
            var leaf = drawItem.Leaf;
            var leafIndex = drawItem.LeafIndex;
            var leafGates = gateResolver?.Invoke(leaf);
            var exclusionReason = leafExclusion(leaf);
            if (leaf.Vertices.Length < 3 ||
                exclusionReason != null)
            {
                if (debugCollector != null && ownsLeaf(leaf))
                {
                    var (skipMin, skipMax) = ComputeBbox(leaf.Vertices);
                    var reason = leaf.Vertices.Length < 3
                        ? "too_few_vertices"
                        : exclusionReason!;
                    debugCollector.AddRejection(new Ps2GeomLeafRejection(
                        mdlName, "writer", reason, leafIndex,
                        leaf.Vertices.Length, leaf.DmaTex0, skipMin, skipMax));
                }

                continue;
            }

            var textureChecksum = Ps2WorldzoneMaterialWriter.ResolvePs2GeomTextureChecksum(leaf, tex0Resolver);
            var geometryKey = Ps2GeomDestinationAlphaSynthesis.CreateLeafGeometryKey(leaf);
            if (Ps2WorldzoneMaterialWriter.ShouldSkipRedundantWorldzoneBlendLayer(leaf, textureChecksum, geometryKey,
                    recentAlphaMasks))
            {
                if (debugCollector != null && ownsLeaf(leaf))
                {
                    var (skipMin, skipMax) = ComputeBbox(leaf.Vertices);
                    debugCollector.AddRejection(new Ps2GeomLeafRejection(
                        mdlName, "writer", "redundant_blend_layer", leafIndex,
                        leaf.Vertices.Length, leaf.DmaTex0, skipMin, skipMax));
                }

                continue;
            }

            var masked = maskedLayers.Find(leaf);
            var usesSynthesizedDestinationAlpha = masked is not null;
            if (masked is { } painted)
            {
                (leaf, textureChecksum) = (painted.Surface, painted.Checksum);
                syntheticTextures[textureChecksum] = painted.Picture;
            }
            else if (textureChecksum != 0 && effectiveTexaTextureProvider != null &&
                Ps2GeomDestinationAlphaSynthesis.TryCreateSyntheticTexture(
                    leaf,
                    textureChecksum,
                    Ps2GeomRenderSemantics.GetWorldzoneRenderOrderKey(leaf),
                    destinationAlphaMasks,
                    recentAlphaMasks,
                    effectiveTexaTextureProvider,
                    syntheticTextures,
                    out var syntheticTextureChecksum))
            {
                textureChecksum = syntheticTextureChecksum;
                usesSynthesizedDestinationAlpha = true;
            }

            var alphaModePng = textureChecksum != 0
                ? effectiveTexaTextureProvider?.Invoke(textureChecksum, leaf.DmaTexa)
                : null;
            var alphaMode = masked is not null
                ? "BLEND"
                : Ps2MaterialWriter.ClassifyPs2GeomEffectiveAlphaMode(leaf, alphaModePng, usesSynthesizedDestinationAlpha);
            var depthMode = alphaMode;
            if (space == "qb" && alphaMode == "BLEND" && alphaModePng is not null && !leaf.IsBillboard &&
                Ps2GeomRenderSemantics.IsStandardSourceAlphaBlend((byte)(leaf.DmaAlpha1 & 0xFF)))
            {
                alphaMode = Ps2ShownTexels.Classify(leaf, alphaModePng);
            }

            // Vertices are exported at their AUTHORED positions. The PS2 resolves
            // coplanar multi-pass stacks by submission order, so instead of baking
            // a depth-bias offset into the mesh (the pre-B1 approach — it corrupted
            // every blend/mask leaf's geometry and its sub-millimetre magnitude was
            // below depth-buffer precision at distance anyway), draw order ships as
            // metadata: DrawIndex/PassIndex reach GLB extras (the three.js viewer
            // enforces submission order via renderOrder + LEQUAL, exactly like the
            // GS) and the .blend importer applies the separation vector below at
            // OBJECT level, where EEVEE needs it and users can remove it.
            if (!overlapGroupIds.TryGetValue(geometryKey, out var overlapGroup))
            {
                overlapGroup = overlapGroupIds.Count;
                overlapGroupIds[geometryKey] = overlapGroup;
            }

            overlapPassCounters.TryGetValue(geometryKey, out var passIndex);
            overlapPassCounters[geometryKey] = passIndex + 1;

            var showsOneSide = isLevel && Ps2GeomRenderSemantics.ShowsOneSide(leaf);
            var depthBias = Ps2GeomRenderSemantics.ComputeWorldzoneMaterialDepthBias(leaf, depthMode, passIndex);
            var blendOffset = Vector3.Zero;
            if (depthBias > 0f && coordinateScale > 0f)
            {
                var offsetDirection = ComputeOverlayOffsetDirection(leaf.Vertices, showsOneSide);
                blendOffset = offsetDirection * (depthBias * scene.Inch * coordinateScale);
            }

            var sourceVertices = leaf.Vertices;
            if (!drawnShapes.TryGetValue(geometryKey, out var drawn))
            {
                drawnShapes[geometryKey] = drawn = [];
            }

            var separation = blendOffset;
            if (alphaMode == "BLEND" && drawn.FindIndex(shape => HaveSamePolygons(shape.Vertices, sourceVertices)) is >= 0 and var below)
            {
                separation = drawn[below].Separation;
            }

            drawn.Add((sourceVertices, separation));
            var (min, max) = ComputeBbox(sourceVertices);
            var localOrigin = (min + max) * 0.5f;
            var localizedVertices = LocalizePs2Vertices(sourceVertices, localOrigin, coordinateScale, sectorColour?.Invoke(leaf));

            var materialIndex = Ps2WorldzoneMaterialWriter.GetOrCreatePs2WorldzoneMaterial(
                document,
                materialCache,
                leaf,
                null,
                effectiveTexaTextureProvider,
                tex0Resolver,
                textureChecksum,
                usesSynthesizedDestinationAlpha,
                alphaMode,
                showsOneSide);
            var preserveVertexAlpha = masked is not null || Ps2SceneGeometryWriter.ShouldPreservePs2GeomVertexAlpha(leaf, alphaMode);

            var emittedLeaf = false;
            for (var placementIndex = 0; placementIndex < instances.Count; placementIndex++)
            {
                var (position, rotation) = instances[placementIndex];
                var mesh = new ModelMesh
                {
                    Name = $"{mdlName}_{space}_leaf_{leafIndex:D5}"
                };
                var primitive = Ps2SceneGeometryWriter.AddPs2StripPrimitive(
                    mesh,
                    "strip",
                    materialIndex,
                    localizedVertices,
                    false,
                    null,
                    preserveVertexAlpha,
                    false,
                    showsOneSide: showsOneSide);

                if (primitive == null)
                {
                    continue;
                }

                emittedLeaf = true;
                primitive.NativeMetadata.Add(
                    Ps2WorldzoneMaterialWriter.MakePs2GsMetadata(leaf, tex0Resolver, "ps2_worldzone_leaf"));
                primitive.NativeMetadata.Add(new Ps2WorldzoneLeafRenderMetadata(
                    mdlName,
                    leafIndex,
                    space,
                    Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, leafGates).ToString(),
                    Ps2GeomRenderSemantics.GetWorldzoneRenderOrderKey(leaf),
                    leaf.IsBillboard,
                    leaf.IsLocalSpace,
                    leaf.Colour,
                    leaf.Flags,
                    drawItem.DrawIndex,
                    passIndex,
                    overlapGroup,
                    blendOffset.X,
                    blendOffset.Y,
                    blendOffset.Z) { GltfSeparation = separation });
                if (leaf.BillboardDescriptor is { } billboard)
                {
                    primitive.NativeMetadata.Add(new Ps2WorldzoneBillboardMetadata(
                        billboard.Kind.ToString(),
                        billboard.Anchor.X, billboard.Anchor.Y, billboard.Anchor.Z,
                        billboard.Size.X, billboard.Size.Y,
                        billboard.PivotLocal.X, billboard.PivotLocal.Y, billboard.PivotLocal.Z,
                        billboard.Axis.X, billboard.Axis.Y, billboard.Axis.Z));
                }

                var nodePosition = position + Vector3.Transform(localOrigin, rotation);
                nodePosition *= coordinateScale;
                var nodeName = instances.Count == 1
                    ? mesh.Name
                    : $"{mesh.Name}_p{placementIndex:D4}";
                ModelDocumentGeometryAdapter.AddMeshNode(document, nodeName, mesh,
                    CreateTransform(rotation, nodePosition));
            }

            if (emittedLeaf && debugCollector != null)
            {
                var resolution = debugTex0Resolver?.Invoke(leaf.DmaTex0, leaf.GroupChecksum);
                debugCollector.AddMaterial(new Ps2GeomMaterialDebugRecord(
                    mdlName,
                    leafIndex,
                    space,
                    drawItem.DrawIndex,
                    passIndex,
                    overlapGroup,
                    leaf.IsBillboard,
                    leaf.Checksum,
                    leaf.Flags,
                    leafGates?.CreatedAtStart ?? false,
                    leafGates?.CreatedFromTod ?? 0,
                    leafGates?.CreatedFromVariable ?? 0,
                    leaf.DmaAlpha1,
                    leaf.DmaTest1,
                    leaf.DmaFrame1,
                    alphaMode,
                    Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, leafGates).ToString(),
                    Ps2GeomRenderSemantics.GetWorldzoneRenderOrderKey(leaf),
                    leaf.GroupChecksum,
                    leaf.DmaTex0,
                    textureChecksum,
                    usesSynthesizedDestinationAlpha,
                    alphaModePng != null,
                    resolution?.ResolveMode ?? "",
                    resolution?.SourceLabel ?? "",
                    resolution?.EntryLabel ?? "",
                    Ps2GeomRenderSemantics.ClassifyPortableBakeClass((byte)(leaf.DmaAlpha1 & 0xFF)),
                    leaf.Vertices.Length,
                    min,
                    max));
            }

            if (emittedLeaf &&
                textureChecksum != 0 &&
                Ps2GeomRenderSemantics.WritesFramebufferAlpha(leaf) &&
                !Ps2GeomRenderSemantics.UsesDestinationAlphaBlend((byte)(leaf.DmaAlpha1 & 0xFF)))
            {
                recentAlphaMasks[geometryKey] =
                    new Ps2DestinationAlphaMaskCandidate(geometryKey, textureChecksum, leaf);
            }
        }
    }

    private static Ps2Vertex[] LocalizePs2Vertices(Ps2Vertex[] vertices, Vector3 origin, float scale, uint? sectorColour)
    {
        if (vertices.Length == 0)
        {
            return vertices;
        }

        var result = new Ps2Vertex[vertices.Length];
        Ps2WorldzoneVertexColour? tint = sectorColour is { } rgb ? Ps2WorldzoneVertexColour.FromSector(rgb) : null;
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            result[i] = CopyPs2Vertex(vertex, (vertex.Position - origin) * scale, tint);
        }

        return result;
    }

    private static Ps2Vertex CopyPs2Vertex(Ps2Vertex vertex, Vector3 position, Ps2WorldzoneVertexColour? tint)
    {
        var rgba = new Vector4(vertex.R, vertex.G, vertex.B, vertex.A);
        var colour = tint?.Apply(rgba) ?? rgba;
        return new Ps2Vertex(
            position,
            vertex.Normal,
            (byte)colour.X,
            (byte)colour.Y,
            (byte)colour.Z,
            vertex.A,
            vertex.U,
            vertex.V,
            vertex.HasNormal,
            vertex.HasColor,
            vertex.HasUV,
            vertex.IsStripRestart,
            vertex.BoneIndex0,
            vertex.BoneIndex1,
            vertex.BoneIndex2,
            vertex.BoneWeight0,
            vertex.BoneWeight1,
            vertex.BoneWeight2,
            vertex.HasSkinData)
            { SourcePositionW = vertex.SourcePositionW };
    }

    internal static (Vector3 Min, Vector3 Max) ComputeBbox(Ps2Vertex[] vertices)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var position in vertices.Select(static vertex => vertex.Position))
        {
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        return (min, max);
    }

    private static bool HaveSamePolygons(Ps2Vertex[] first, Ps2Vertex[] second) =>
        first.Length == second.Length && first.Zip(second).All(static pair =>
            pair.First.Position == pair.Second.Position && pair.First.IsStripRestart == pair.Second.IsStripRestart);

    /// <summary>Tells to which side of a surface a layer on it goes.</summary>
    /// <param name="vertices">The layer's corners.</param>
    /// <param name="showsOneSide">Whether they store which side is the front.</param>
    internal static Vector3 ComputeOverlayOffsetDirection(Ps2Vertex[] vertices, bool showsOneSide)
    {
        if (showsOneSide)
        {
            var front = Vector3.Zero;
            for (var i = 2; i < vertices.Length; i++)
            {
                if (!vertices[i].IsStripRestart)
                {
                    var around = Vector3.Cross(vertices[i - 1].Position - vertices[i - 2].Position, vertices[i].Position - vertices[i - 2].Position);
                    front += Ps2GeomRenderSemantics.FacesAlongUploadOrder(vertices[i]) ? around : -around;
                }
            }

            if (front.LengthSquared() > 1e-8f)
            {
                return Vector3.Normalize(front);
            }
        }

        var normal = Vector3.Zero;
        foreach (var vertex in vertices)
        {
            if (!vertex.HasNormal || vertex.Normal.LengthSquared() <= 1e-8f)
            {
                continue;
            }

            normal += Vector3.Normalize(vertex.Normal);
        }

        if (normal.LengthSquared() <= 1e-8f)
        {
            normal = ComputeStripNormal(vertices);
        }

        if (normal.LengthSquared() <= 1e-8f)
        {
            return Vector3.UnitY;
        }

        normal = Vector3.Normalize(normal);
        return Math.Abs(normal.Y) > 0.5f && normal.Y < 0 ? -normal : normal;
    }

    private static Vector3 ComputeStripNormal(Ps2Vertex[] vertices)
    {
        var normal = Vector3.Zero;
        var stripStart = 0;
        var lastWasRestart = false;

        for (var i = 0; i < vertices.Length; i++)
        {
            if (vertices[i].IsStripRestart)
            {
                if (!lastWasRestart)
                {
                    stripStart = i;
                }

                lastWasRestart = true;
                continue;
            }

            lastWasRestart = false;
            var localIndex = i - stripStart;
            if (localIndex < 2)
            {
                continue;
            }

            var a = (localIndex & 1) == 0 ? vertices[i - 2].Position : vertices[i - 1].Position;
            var b = (localIndex & 1) == 0 ? vertices[i - 1].Position : vertices[i - 2].Position;
            var c = vertices[i].Position;
            var cross = Vector3.Cross(b - a, c - a);
            if (cross.LengthSquared() > 1e-8f)
            {
                normal += Vector3.Normalize(cross);
            }
        }

        return normal;
    }

    private static Matrix4x4 CreateTransform(Quaternion rotation, Vector3 translation)
    {
        var transform = Matrix4x4.CreateFromQuaternion(rotation);
        transform.Translation = translation;
        return transform;
    }
}
