using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies ordinary DDM geometry after the native parser has prepared coordinates, materials and PNGs.</summary>
internal static class DdmNeutralSceneAdapter
{
    /// <summary>Returns a complete neutral snapshot or the exact native capability requiring the existing writer.</summary>
    internal static bool TryAdapt(ModelDocument document, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? unsupportedReason, CancellationToken cancellationToken) =>
        TryAdapt(document, out scene, out unsupportedReason, false, null, cancellationToken);

    /// <summary>Prepares ordinary opaque DDM geometry for direct native rendering, including the existing normal treatment.</summary>
    /// <param name="document">The stable parsed source; its vertices and materials remain unchanged.</param>
    /// <param name="scene">An owned neutral snapshot when both geometry and preview capabilities are supported.</param>
    /// <param name="unsupportedReason">The capability requiring the compatibility viewer, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission, normal aggregation and copying.</param>
    /// <returns>True when a complete direct-preview snapshot was produced.</returns>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument document,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken) =>
        TryAdapt(document, out scene, out unsupportedReason, true, null, cancellationToken);

    /// <summary>Retains the caller's exact input identity for native inspection without changing export preparation.</summary>
    /// <param name="document">The stable parsed source whose geometry is copied.</param>
    /// <param name="sourceIdentity">The caller-supplied input identity; this label does not authorize navigation.</param>
    /// <param name="scene">The admitted immutable scene with the supplied inspection source label.</param>
    /// <param name="unsupportedReason">The capability requiring compatibility rendering, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission and geometry preparation.</param>
    /// <returns>True when the complete native preview is supported.</returns>
    /// <exception cref="ArgumentException">The supplied identity is empty or whitespace.</exception>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken);
    }

    /// <summary>Copies explicitly supported placed DDM content for the shared world presenter without changing model/export admission.</summary>
    /// <param name="document">The fully parsed level, retaining original hierarchy and reused mesh indices.</param>
    /// <param name="sourceIdentity">The exact caller-retained source occurrence, never a display-name lookup.</param>
    /// <param name="scene">The complete immutable native scene when every required capability is supported.</param>
    /// <param name="unsupportedReason">The explicit reason to retain the compatibility viewer.</param>
    /// <param name="cancellationToken">Cancels capability checks and bounded source copying.</param>
    /// <returns>True only for a complete supported placed-DDM scene.</returns>
    internal static bool TryAdaptForNativeWorld(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken,
            forPlacedWorld: true);
    }

    /// <summary>Copies one admitted scene, smoothing only direct-preview copies while preserving the export boundary.</summary>
    private static bool TryAdapt(ModelDocument document, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? unsupportedReason, bool forNativePreview, string? sourceIdentity, CancellationToken cancellationToken,
        bool forPlacedWorld = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        unsupportedReason = UnsupportedReason(document, forPlacedWorld, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (unsupportedReason is not null)
        {
            return false;
        }
        if (forNativePreview)
        {
            unsupportedReason = NativePreviewUnsupportedReason(document, forPlacedWorld, cancellationToken);
            if (unsupportedReason is not null)
            {
                return false;
            }
        }

        var images = new List<SceneImage>(document.Textures.Count);
        var samplers = new List<SceneSampler>(document.Textures.Count);
        foreach (var texture in document.Textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extras = texture.NativeChecksum is { } checksum
                ? SceneJson.Serialize(new JsonObject { ["neversoftNativeChecksum"] = checksum }) : null;
            images.Add(new SceneImage(texture.Name, texture.PngBytes, extras));
            var filter = texture.NearestFilter ? SceneTextureFilter.Nearest : SceneTextureFilter.Automatic;
            samplers.Add(new SceneSampler(Wrap(texture.WrapU), Wrap(texture.WrapV), filter, filter));
        }
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SceneTextureBinding? binding = material.TextureIndex is { } image && (uint)image < (uint)images.Count
                ? new SceneTextureBinding(image, image) : null;
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, binding, Alpha(material.AlphaMode),
                material.AlphaCutoff, material.DoubleSided, material.Unlit, MaterialExtras(material)));
        }
        var fallbackIndex = materials.Count;
        if (document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Any(primitive => (uint)primitive.MaterialIndex >= (uint)materials.Count))
        {
            materials.Add(new SceneMaterial("default", Vector4.One, doubleSided: true));
        }

        var meshes = new List<SceneMesh>(document.Meshes.Count);
        foreach (var mesh in document.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var drawOrder = forPlacedWorld ? GetNativeWorldDrawOrder(mesh, cancellationToken) : null;
            var materialVariants = drawOrder is null ? null : new Dictionary<int, int>();
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            var smoothing = forNativePreview && !document.PreserveVertexNormals
                ? DdmNormalSmoothing.Create(mesh, document.Materials.Count, cancellationToken) : null;
            for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primitive = mesh.Primitives[primitiveIndex];
                var vertices = Vertices(primitive, primitiveIndex, smoothing, cancellationToken);
                var material = (uint)primitive.MaterialIndex < (uint)document.Materials.Count
                    ? primitive.MaterialIndex : fallbackIndex;
                if (drawOrder is not null)
                {
                    if (!materialVariants!.TryGetValue(material, out var variant))
                    {
                        variant = materials.Count;
                        materials.Add(CreateNativeWorldMaterial(materials[material], drawOrder));
                        materialVariants.Add(material, variant);
                    }
                    material = variant;
                }
                primitives.Add(new ScenePrimitive(primitive.Name, vertices, primitive.Indices, material,
                    SceneColorEncoding.UnsignedShortNormalized));
            }
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }
        var nodes = document.Nodes.Select(static node =>
            new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)).ToArray();
        scene = new SharedModelDocument("DDM", document.Name, Scenes(document), nodes, meshes, materials, images, samplers,
            sourceIdentity: sourceIdentity);
        if (forPlacedWorld)
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken);
        }
        else
        {
            SceneValidation.Validate(scene, cancellationToken);
        }
        return true;
    }

    /// <summary>Reads the first mesh-level ordering declaration used by the existing GLB compatibility viewer.</summary>
    /// <param name="mesh">The parser's rank-grouped mesh, without modifying its primitive order.</param>
    /// <param name="cancellationToken">Cancels metadata traversal.</param>
    /// <returns>The first nonnegative draw declaration, or null for an ordinary unranked mesh.</returns>
    private static MeshDrawOrderMetadata? GetNativeWorldDrawOrder(ModelMesh mesh, CancellationToken cancellationToken)
    {
        foreach (var primitive in mesh.Primitives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var metadata in primitive.NativeMetadata.OfType<MeshDrawOrderMetadata>())
            {
                if (metadata.DrawIndex >= 0)
                {
                    return metadata;
                }
            }
        }
        return null;
    }

    /// <summary>Retains the existing viewer's first nonzero mesh-local separation without baking vertices or hierarchy.</summary>
    /// <param name="mesh">The parser's stable mesh containing per-split presentation metadata.</param>
    /// <param name="cancellationToken">Cancels traversal before publishing the offset.</param>
    /// <returns>The first qualifying local offset, or zero when no rigid separation was declared.</returns>
    internal static Vector3 GetNativeWorldMeshOffset(ModelMesh mesh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        foreach (var primitive in mesh.Primitives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var metadata in primitive.NativeMetadata.OfType<MeshDrawOrderMetadata>())
            {
                var offset = new Vector3(metadata.BlendOffsetX, metadata.BlendOffsetY, metadata.BlendOffsetZ);
                if (metadata.DrawIndex >= 0 && offset.LengthSquared() > 1e-12f)
                {
                    return offset;
                }
            }
        }
        return Vector3.Zero;
    }

    /// <summary>Copies one portable surface into the rank group used by its exact source mesh.</summary>
    /// <param name="material">The unchanged source material summary and texture binding.</param>
    /// <param name="order">Mesh-level priority and view-depth rank from the existing compatibility path.</param>
    /// <returns>A material variant retaining the original surface values and explicit presentation ordering.</returns>
    private static SceneMaterial CreateNativeWorldMaterial(SceneMaterial material, MeshDrawOrderMetadata order)
    {
        var bias = Math.Min(order.PassIndex, 8) * 0.0002;
        return new SceneMaterial(material.Name, material.BaseColor, material.Texture, material.AlphaMode,
            material.AlphaCutoff, material.DoubleSided, material.Unlit, material.ExtrasJson)
        {
            RenderState = new SceneRenderState(drawOrder: new SceneDrawOrder(order.DrawIndex),
                viewDepthOffset: bias > 0 ? new SceneViewDepthOffset(1 - bias, -bias, -0.05 * bias) : null)
        };
    }

    /// <summary>Matches native smoothing votes without welding or reindexing the neutral output.</summary>
    /// <param name="model">The newly built, exclusively owned neutral graph.</param>
    /// <param name="document">The stable native document that supplied the indexed geometry.</param>
    /// <param name="cancellationToken">Cancels source aggregation and output updates.</param>
    internal static void ApplyNativeNormalSmoothing(SharpGLTF.Schema2.ModelRoot model, ModelDocument document,
        CancellationToken cancellationToken)
    {
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = document.Meshes[meshIndex];
            var smoothing = DdmNormalSmoothing.Create(mesh, document.Materials.Count, cancellationToken);
            for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primitive = mesh.Primitives[primitiveIndex];
                var accessor = model.LogicalMeshes[meshIndex].Primitives[primitiveIndex].GetVertexAccessor("NORMAL");
                var normals = accessor.AsVector3Array();
                for (var index = 0; index < primitive.Vertices.Length; index++)
                {
                    if ((index & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    if (smoothing.TryGetNormal(primitiveIndex, primitive.Vertices[index].Position, out var normal))
                    {
                        normals[index] = normal;
                    }
                }
                accessor.UpdateBounds();
            }
        }
    }

    /// <summary>Retains unresolved textures and active DDM blend effects on the compatibility viewer without restricting exports.</summary>
    private static string? NativePreviewUnsupportedReason(ModelDocument document, bool forPlacedWorld,
        CancellationToken cancellationToken)
    {
        if (forPlacedWorld && (document.Nodes.Any(static node => node.Name.StartsWith("sky__", StringComparison.OrdinalIgnoreCase)) ||
            document.Meshes.Any(static mesh => mesh.Name.StartsWith("sky__", StringComparison.OrdinalIgnoreCase))))
        {
            return "DDM sky behavior retains the compatibility viewer.";
        }
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (forPlacedWorld && material.AlphaMode != ModelAlphaMode.Opaque)
            {
                return "Nonopaque placed-DDM surfaces retain the compatibility viewer.";
            }
            foreach (var metadata in material.NativeMetadata.OfType<DdmBlendRenderMetadata>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (metadata.BlendMode != 0)
                {
                    return "DDM blend effects retain the compatibility viewer.";
                }
                if (!string.IsNullOrWhiteSpace(metadata.TextureName) &&
                    !(forPlacedWorld && metadata.TextureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase)) &&
                    (material.TextureIndex is not { } textureIndex || (uint)textureIndex >= (uint)document.Textures.Count))
                {
                    return "An unresolved named DDM texture retains the compatibility viewer.";
                }
            }
        }
        return null;
    }

    /// <summary>Preserves all unsupported native rendering and deformation families on their established path.</summary>
    private static string? UnsupportedReason(ModelDocument document, bool forPlacedWorld, CancellationToken cancellationToken)
    {
        var expectedKind = forPlacedWorld ? ModelSourceKind.DdmPlacedLevel : ModelSourceKind.Ddm;
        if (document.SourceKind != expectedKind)
        {
            return forPlacedWorld ? "Only placed DDM documents use this world adapter." : "Only ordinary DDM documents use this pilot.";
        }
        if (document.Skeletons.Count > 0 || document.Animations.Count > 0 || document.PerspectiveCameras.Count > 0)
        {
            return "Skin, animation and camera domains retain the native exporter.";
        }
        if (document.NativeMetadata.Count > 0 || document.VisibilityGroups.Count > 0 ||
            document.Nodes.Any(static node => node.NativeMetadata.Count > 0))
        {
            return "Native scene, visibility and node behavior retain the native exporter.";
        }
        if (document.Materials.Any(static material => material.NativeMetadata.Any(static metadata => metadata is not DdmBlendRenderMetadata)))
        {
            return "A non-DDM material extension requires its native rendering policy.";
        }
        if (document.Textures.Any(static texture => texture.NativePspMipLevels is not null || texture.PngBytes is not { Length: > 0 }))
        {
            return "Native mip data or an unresolved image requires the existing texture path.";
        }
        if (document.Meshes.Count == 0)
        {
            return "Empty documents retain the native empty-result behavior.";
        }
        foreach (var mesh in document.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count > 0)
            {
                return "Native mesh behavior retains the existing exporter.";
            }
            if (mesh.Primitives.Count == 0)
            {
                return "Empty meshes retain the native empty-result behavior.";
            }
            foreach (var primitive in mesh.Primitives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (primitive.Skin is not null || primitive.MorphTargets is { Count: > 0 } ||
                    primitive.NativeMetadata.Any(metadata => !forPlacedWorld || metadata is not MeshDrawOrderMetadata))
                {
                    return "Skin, morph and native primitive data are outside the ordinary DDM pilot.";
                }
                if (forPlacedWorld)
                {
                    foreach (var order in primitive.NativeMetadata.OfType<MeshDrawOrderMetadata>())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (order.DrawIndex < 0 || order.PassIndex < 0 ||
                            !float.IsFinite(order.BlendOffsetX) || !float.IsFinite(order.BlendOffsetY) ||
                            !float.IsFinite(order.BlendOffsetZ))
                        {
                            return "DDM ordering requires nonnegative ranks and finite separation offsets.";
                        }
                    }
                }
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Indices.Length == 0)
                {
                    return "Non-triangle or empty primitives retain the native writer.";
                }
                for (var index = 0; index < primitive.Vertices.Length; index++)
                {
                    if ((index & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    var vertex = primitive.Vertices[index];
                    if (vertex.PsxPacketColor.HasValue || vertex.PsxPrimitiveFlags != Vector3.Zero ||
                        vertex.TextureWibble.HasValue || vertex.ColourPulseChannel != 0)
                    {
                        return "Native packet color, wibble and pulse attributes retain the existing vertex writer.";
                    }
                    if (vertex.Color.X is < 0 or > 1 || vertex.Color.Y is < 0 or > 1 ||
                        vertex.Color.Z is < 0 or > 1 || vertex.Color.W is < 0 or > 1)
                    {
                        return "Native overbright colors retain the existing floating-point vertex path.";
                    }
                }
                if (HasCoincidentTriangleCorners(primitive, cancellationToken))
                {
                    return "Triangles with coincident corners retain native triangle rejection and smoothing.";
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    /// <summary>Declines triangles with coincident corners before the pinned native writer's vertex-rejection policy matters.</summary>
    /// <param name="primitive">A triangle primitive already accepted by the native-feature gate.</param>
    /// <param name="cancellationToken">Cancels inspection of long index arrays.</param>
    /// <returns>True when any triangle contains two exactly coincident positions.</returns>
    /// <exception cref="InvalidDataException">The primitive has incomplete or out-of-range indices.</exception>
    private static bool HasCoincidentTriangleCorners(ModelPrimitive primitive, CancellationToken cancellationToken)
    {
        if (primitive.Indices.Length % 3 != 0)
        {
            throw new InvalidDataException("DDM contains incomplete triangle indices.");
        }
        for (var corner = 0; corner < primitive.Indices.Length; corner += 3)
        {
            if ((corner & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var first = primitive.Indices[corner];
            var second = primitive.Indices[corner + 1];
            var third = primitive.Indices[corner + 2];
            if ((uint)first >= (uint)primitive.Vertices.Length || (uint)second >= (uint)primitive.Vertices.Length ||
                (uint)third >= (uint)primitive.Vertices.Length)
            {
                throw new InvalidDataException("DDM contains an out-of-range triangle index.");
            }
            var a = primitive.Vertices[first].Position;
            var b = primitive.Vertices[second].Position;
            var c = primitive.Vertices[third].Position;
            if (a == b || a == c || b == c)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Copies exact vertex values while allowing cancellation during large source enumerations.</summary>
    private static IEnumerable<SceneVertex> Vertices(ModelPrimitive primitive, int primitiveIndex,
        DdmNormalSmoothing? smoothing, CancellationToken cancellationToken)
    {
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var vertex = primitive.Vertices[index];
            var normal = smoothing is not null && smoothing.TryGetNormal(primitiveIndex, vertex.Position, out var smoothed)
                ? smoothed : vertex.Normal;
            yield return new SceneVertex(vertex.Position, normal, vertex.Color, vertex.TexCoord);
        }
    }

    /// <summary>Preserves authored roots and computes topological roots only when no scenes were supplied.</summary>
    private static SceneDefinition[] Scenes(ModelDocument document)
    {
        if (document.Scenes.Count > 0)
        {
            return document.Scenes.Select(static scene => new SceneDefinition(scene.Name, scene.RootNodeIndices)).ToArray();
        }
        var children = document.Nodes.SelectMany(static node => node.ChildNodeIndices).ToHashSet();
        return [new SceneDefinition(document.Name, Enumerable.Range(0, document.Nodes.Count).Where(index => !children.Contains(index)))];
    }

    /// <summary>Preserves every original DDM blend record without reflection or replacing the portable baked surface.</summary>
    private static string? MaterialExtras(RenderMaterial material)
    {
        if (material.NativeMetadata.Count == 0)
        {
            return null;
        }
        var records = new JsonArray();
        foreach (var metadata in material.NativeMetadata.Cast<DdmBlendRenderMetadata>())
        {
            records.Add((JsonNode)new JsonObject
                {
                    ["kind"] = metadata.Kind,
                    ["blendMode"] = metadata.BlendMode,
                    ["drawOrder"] = metadata.DrawOrder,
                    ["textureName"] = metadata.TextureName,
                    ["diffuseR"] = metadata.DiffuseR,
                    ["diffuseG"] = metadata.DiffuseG,
                    ["diffuseB"] = metadata.DiffuseB,
                    ["diffuseA"] = metadata.DiffuseA
                });
        }
        return SceneJson.Serialize(new JsonObject { ["neversoftDdmBlend"] = new JsonObject { ["version"] = 1, ["records"] = records } });
    }

    /// <summary>Maps portable surface alpha without changing native fallback policy.</summary>
    private static SceneAlphaMode Alpha(ModelAlphaMode mode) => mode switch
    {
        ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
        ModelAlphaMode.Mask => SceneAlphaMode.Mask,
        ModelAlphaMode.Blend => SceneAlphaMode.Blend,
        _ => throw new InvalidDataException("Unsupported DDM alpha mode.")
    };

    /// <summary>Retains each texture's authored wrapping policy.</summary>
    private static SceneTextureWrap Wrap(ModelTextureWrap wrap) => wrap switch
    {
        ModelTextureWrap.Repeat => SceneTextureWrap.Repeat,
        ModelTextureWrap.ClampToEdge => SceneTextureWrap.ClampToEdge,
        ModelTextureWrap.MirroredRepeat => SceneTextureWrap.MirroredRepeat,
        _ => throw new InvalidDataException("Unsupported DDM texture wrapping.")
    };
}
