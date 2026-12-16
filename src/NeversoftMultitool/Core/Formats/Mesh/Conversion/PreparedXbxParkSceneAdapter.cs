// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies an admitted prepared Xbx park with its independently textured camera-relative sky.</summary>
/// <remarks>
/// This is the existing portable material projection, not a reinterpretation of raw Xbox passes. Prepared PNGs,
/// portable vertex colors and alpha modes are authoritative; raw effects remain in the retained NMT source document.
/// Native callers use the ordinary linear-light program and encoded display blending for reachable Blend materials.
/// The PS3 Skate Shop light and single-layer terrain cutouts use their source-specific alpha inputs.
/// A PS3 terrain-lighting consumer can request the two additional maps and UV streams on supported draws.
/// The caller must retain an opaque backing and must not add a raw-source draw schedule to this projection.
/// </remarks>
internal static class PreparedXbxParkSceneAdapter
{
    /// <summary>Copies a supported main/sky document into an owned scene snapshot.</summary>
    /// <param name="document">The stable prepared composition; the caller owns its source lifetime.</param>
    /// <param name="sourceIdentity">The exact retained source occurrence, independent of its display name.</param>
    /// <param name="sourceFormat">The independently admitted game profile.</param>
    /// <param name="composition">The composition declaration, or null for the source-qualified THAW main scene.</param>
    /// <param name="validateLayers">Optional internal game-specific validation of reachable mesh roles.</param>
    /// <param name="scene">The complete owned snapshot, or null after capability refusal.</param>
    /// <param name="reason">The unrepresented prepared behavior requiring the compatibility viewer.</param>
    /// <param name="token">Cancels admission and copying before result publication.</param>
    /// <param name="terrainDraws">Optional native consumer of the original PS3 baked-light bindings.</param>
    /// <param name="animateWibble">Whether the caller supplies a timeline for the qualified Bedroom materials.</param>
    /// <returns>Whether the entire visible prepared scene has an equivalent native representation.</returns>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="ArgumentException">The identity is empty.</exception>
    /// <exception cref="InvalidDataException">The prepared graph or geometry has invalid index domains.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled.</exception>
    /// <remarks>Only a consumer requesting baked lighting resolves its additional source images.</remarks>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity, string sourceFormat,
        NativeRenderMetadata? composition, Func<IReadOnlyList<bool>, string?>? validateLayers,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token,
        List<P8Ps3TerrainDraw>? terrainDraws = null, bool animateWibble = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        var scenes = NeutralSceneCopy.Scenes(document);
        reason = Admit(document, scenes, sourceFormat, composition, validateLayers, out var skyMeshes, out var usedMeshes, token);
        if (reason is not null)
        {
            return false;
        }

        var mipChains = sourceFormat == P8Ps3ParkSceneAdapter.SourceFormat
            ? (document.NativeSource as XbxSceneNativeSource)?.P8Ps3ParkTextures?.MipChains : null;
        var (images, samplers) = composition is PspLevelCompositionMetadata
            ? PspLevelSceneTextures.Copy(document, token)
            : NeutralSceneCopy.ImagesAndSamplers(document, true, token, mipChains);
        var terrain = terrainDraws is not null && sourceFormat == P8Ps3ParkSceneAdapter.SourceFormat &&
                      document.NativeSource is XbxSceneNativeSource { IsP8Ps3Park: true, TextureProvider: { } textures } source
            ? new P8Ps3NativeTerrainLighting(document, source, textures, images, samplers, terrainDraws)
            : null;
        var materials = new List<SceneMaterial>(document.Materials.Count);
        var wibbleTracks = new List<ScenePropertyTrack>();
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            SceneTextureBinding? binding = material.TextureIndex is { } image ? new SceneTextureBinding(image, image) : null;
            if (material.AuthoredDiffuseSampler is { } sampler)
            {
                if (binding is not { } authored || (uint)authored.ImageIndex >= (uint)images.Count ||
                    images[authored.ImageIndex].MipLevels.Count == 0)
                {
                    reason = "The original billboard diffuse mip chain is missing.";
                    return false;
                }
                binding = authored with { SamplerIndex = samplers.Count };
                samplers.Add(sampler);
            }
            var wibble = sourceFormat == ProvingGroundXenParkSceneAdapter.SourceFormat
                ? material.NativeMetadata.OfType<ProvingGroundXenWibble>().SingleOrDefault() : null;
            if (animateWibble && wibble is not null && binding is { } diffuse)
            {
                wibbleTracks.Add(ProvingGroundXenWibblePreview.CreateTrack(materials.Count, wibble));
                materials.Add(ProvingGroundXenWibblePreview.Material(material, diffuse, wibble));
                continue;
            }
            var alpha = NeutralSceneCopy.Alpha(material.AlphaMode);
            var color = material.BaseColor;
            var cutoff = material.AlphaCutoff;
            var maskEdge = SceneMaskEdge.Smoothed;
            float? blendCutoff = null;
            if (sourceFormat == P8Ps3ParkSceneAdapter.SourceFormat)
            {
                if (P8Ps3ParkSceneAdapter.IsSkateShopLight(material))
                {
                    alpha = SceneAlphaMode.Additive;
                }
                else if (P8Ps3ParkCoverage.MaskCutoff(material) is { } strictCutoff)
                {
                    maskEdge = SceneMaskEdge.Exact;
                    cutoff = Math.Min(strictCutoff, 1f);
                    if (strictCutoff > 1f)
                    {
                        // No fragment can pass GREATER with a reference of one.
                        color.W = 0f;
                    }
                }
                else
                {
                    blendCutoff = P8Ps3ParkCoverage.BlendCutoff(material);
                }
            }
            else if (sourceFormat == ProvingGroundXenParkSceneAdapter.SourceFormat)
            {
                if (wibble is not null)
                {
                    alpha = SceneAlphaMode.Additive;
                    blendCutoff = MathF.BitIncrement(wibble.Threshold);
                }
                else
                {
                    blendCutoff = material.NativeMetadata.OfType<ProvingGroundXenBlendCoverage>().SingleOrDefault()?.PreviewCutoff;
                }
            }
            var doubleSided = material.DoubleSided;
            if (sourceFormat == P8Ps3ParkSceneAdapter.SourceFormat &&
                P8Ps3ParkSceneAdapter.IsSkateShopLight(material) &&
                material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { Shader: { } shader }])
            {
                doubleSided = (shader.RenderState[1] & 8) != 0;
            }
            materials.Add(new SceneMaterial(material.Name, color, binding, alpha, cutoff,
                doubleSided, material.Unlit)
            {
                LightingModel = SceneLightingModel.MetallicRoughness,
                BlendAlphaCutoff = blendCutoff,
                MaskEdge = maskEdge
            });
        }
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                // Empty prepared draws have no raster contribution and cannot form a Shared triangle primitive.
                if (primitive.Indices.Length == 0)
                {
                    continue;
                }
                SceneTextureCoordinates[]? secondary = primitive.SecondaryTexCoords is { } uv
                    ? [new SceneTextureCoordinates(uv.Select(PortableTexCoord), token)] : null;
                var vertices = Vertices(primitive, token);
                int? materialIndex = primitive.MaterialIndex < 0 ? null : primitive.MaterialIndex;
                var extras = primitive.ProvingGroundXenTerrainDraw?.ToSceneExtras();
                if (terrain is not null && usedMeshes[meshes.Count] &&
                    terrain.Copy(primitive, meshes.Count, primitives.Count, token) is { } attributes)
                {
                    primitives.Add(new ScenePrimitive(primitive.Name, vertices, primitive.Indices, materialIndex,
                        extrasJson: extras, additionalTextureCoordinates: secondary) { Attributes = attributes });
                }
                else
                {
                    primitives.Add(new ScenePrimitive(primitive.Name, vertices, primitive.Indices, materialIndex,
                        extrasJson: extras, additionalTextureCoordinates: secondary));
                }
            }
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }
        var nodes = new List<SceneNode>(document.Nodes.Count);
        var bellXen = sourceFormat == ProvingGroundXenParkSceneAdapter.SourceFormat &&
                      document.NativeSource is XbxSceneNativeSource { IsProvingGroundXenBell: true };
        foreach (var node in document.Nodes)
        {
            token.ThrowIfCancellationRequested();
            var billboard = (sourceFormat == ProvingGroundPs3ParkSceneAdapter.SourceFormat || bellXen) &&
                node.MeshIndex is { } drawMesh && document.Meshes[drawMesh].Primitives is [var draw]
                ? draw.NativeMetadata.OfType<ProvingGroundBellBillboardMetadata>().SingleOrDefault()
                : null;
            if (billboard is not null && (!node.Transform.IsIdentity || node.ChildNodeIndices.Count != 0))
            {
                throw new InvalidDataException("The Bell billboard must retain its original untransformed draw node.");
            }
            nodes.Add(new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex,
                presentation: node.MeshIndex is { } mesh && skyMeshes[mesh]
                    ? new SceneNodePresentation(isSky: true) : null)
            {
                Billboard = billboard?.ToSceneBillboard()
            });
        }
        SceneAnimation[]? animations = wibbleTracks.Count != 0
            ? [new SceneAnimation("Wibble", [], propertyTracks: wibbleTracks)] : null;
        var result = new SharedDocument(sourceFormat, document.Name, scenes, nodes,
            meshes, materials, images, samplers, animations, sourceIdentity: sourceIdentity);
        // Proving Ground PS3 and Xbox 360 Bell can supply above-unit RGB for a diffuse material.
        // The Direct3D shader consumes these finite factors without clamping.
        if (animations is not null || sourceFormat == ProvingGroundPs3ParkSceneAdapter.SourceFormat || bellXen)
        {
            SceneValidation.ValidateStructure(result, token);
        }
        else if (terrainDraws is { Count: > 0 })
        {
            SceneValidation.ValidateWithVertexAttributes(result, token);
        }
        else
        {
            SceneValidation.Validate(result, token);
        }
        token.ThrowIfCancellationRequested();
        scene = result;
        return true;
    }

    /// <summary>Checks only reachable nonempty draws for material effects; graph and source-wide behavior remain explicit.</summary>
    /// <param name="document">The borrowed prepared composition.</param>
    /// <param name="scenes">The prepared scene roots, including a rigid model's implicit scene.</param>
    /// <param name="sourceFormat">The game and projection requested by the caller.</param>
    /// <param name="composition">The profile declaration permitted by the game-specific gate.</param>
    /// <param name="validateLayers">The internal layer check, run only after ordinary draw admission.</param>
    /// <param name="skyMeshes">Mesh-indexed sky declarations, without changing node or primitive identities.</param>
    /// <param name="usedMeshes">Meshes reachable from the selected scene roots.</param>
    /// <param name="token">Cancels between graph edges, draws and bounded vertex batches.</param>
    /// <returns>A concise refusal, or null for a complete supported composition.</returns>
    private static string? Admit(ModelDocument document, SceneDefinition[] scenes, string sourceFormat, NativeRenderMetadata? composition,
        Func<IReadOnlyList<bool>, string?>? validateLayers, out bool[] skyMeshes, out bool[] usedMeshes, CancellationToken token)
    {
        skyMeshes = new bool[document.Meshes.Count];
        usedMeshes = new bool[document.Meshes.Count];
        if (composition is null && (document.NativeSource, sourceFormat) is not
            ((XbxSceneNativeSource { IsThawXenPark: true }, ThawXenParkSceneAdapter.SourceFormat) or
             (XbxSceneNativeSource { IsP8XenPark: true }, P8XenParkSceneAdapter.SourceFormat) or
             (XbxSceneNativeSource { IsP8Ps3Park: true }, P8Ps3ParkSceneAdapter.SourceFormat) or
             (XbxSceneNativeSource { IsProvingGroundPs3Park: true }, ProvingGroundPs3ParkSceneAdapter.SourceFormat) or
             (XbxSceneNativeSource { IsProvingGroundPs3Prop: true }, ProvingGroundPs3ParkSceneAdapter.PropSourceFormat) or
             (XbxSceneNativeSource { IsProvingGroundXenPark: true }, ProvingGroundXenParkSceneAdapter.SourceFormat) or
             (XbxSceneNativeSource { IsProvingGroundXenProp: true }, ProvingGroundXenParkSceneAdapter.PropSourceFormat)))
        {
            return "An original main park scene is required.";
        }
        // The level's nodes decided what the document has when it was made. A change of a switch makes it again.
        var unsupportedVisibility = document.VisibilityGroups.Count != 0 &&
            composition is not (Thps4PcLevelCompositionMetadata or Thug2XbxLevelCompositionMetadata) &&
            (sourceFormat != P8Ps3ParkSceneAdapter.SourceFormat ||
             document.NativeSource is not XbxSceneNativeSource { AppliedTrainingVisibility: { } applied } ||
             !applied.SequenceEqual(document.VisibilityGroups));
        if (scenes.Length != 1 || composition is not null && document.Scenes.Count == 0 ||
            document.Skeletons.Count != 0 || document.Animations.Count != 0
            || document.PerspectiveCameras.Count != 0 || unsupportedVisibility
            || document.NativeMetadata.Any(value => !ReferenceEquals(value, composition) && value is not CollisionOverlayRenderMetadata))
        {
            return "The prepared park contains unsupported scene behavior.";
        }

        var reached = new bool[document.Nodes.Count];
        var children = new bool[document.Nodes.Count];
        foreach (var node in document.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.MeshIndex is { } meshIndex && (uint)meshIndex >= (uint)document.Meshes.Count)
            {
                throw new InvalidDataException("Invalid park mesh.");
            }
            if (node.NativeMetadata.Count != 0)
            {
                return "The prepared park contains unsupported node behavior.";
            }
            foreach (var child in node.ChildNodeIndices)
            {
                if ((uint)child >= (uint)children.Length)
                {
                    throw new InvalidDataException("Invalid park child node.");
                }
                children[child] = true;
            }
        }
        var pending = new Stack<int>(scenes[0].RootNodeIndices);
        while (pending.TryPop(out var index))
        {
            token.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)reached.Length)
            {
                throw new InvalidDataException("Invalid park root node.");
            }
            if (reached[index])
            {
                continue;
            }
            reached[index] = true;
            var node = document.Nodes[index];
            if (node.MeshIndex is { } mesh)
            {
                if ((uint)mesh >= (uint)usedMeshes.Length)
                {
                    throw new InvalidDataException("Invalid park mesh.");
                }
                usedMeshes[mesh] = true;
            }
            foreach (var child in node.ChildNodeIndices)
            {
                pending.Push(child);
            }
        }
        var main = false;
        var sky = false;
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (!usedMeshes[meshIndex])
            {
                continue;
            }
            var mesh = document.Meshes[meshIndex];
            if (mesh.NativeMetadata.Count != 0 || (mesh.Primitives.Count != 1 && mesh.Primitives.Any(
                    static draw => draw.NativeMetadata.Any(static rule => rule is ProvingGroundBellBillboardMetadata))))
            {
                return "The prepared park contains unsupported mesh behavior.";
            }
            bool? meshSky = null;
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Indices.Length == 0)
                {
                    continue;
                }
                var refusal = PrimitiveReason(document, primitive, composition, token);
                if (refusal is not null)
                {
                    return refusal;
                }
                var skyTag = primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().FirstOrDefault();
                var isSky = skyTag is not null;
                if (meshSky.HasValue && meshSky != isSky)
                {
                    return "Mixed main/sky primitives require separate nodes.";
                }
                meshSky = isSky;
                main |= !isSky;
                sky |= isSky;
            }
            skyMeshes[meshIndex] = meshSky == true;
        }
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var node = document.Nodes[index];
            if (node.MeshIndex is { } mesh && (uint)mesh < (uint)skyMeshes.Length && skyMeshes[mesh]
                && (children[index] || node.ChildNodeIndices.Count != 0))
            {
                return "Nested sky nodes require an explicit shared-anchor policy.";
            }
            if (children[index] && node.MeshIndex is { } childMesh &&
                document.Meshes[childMesh].Primitives is [var draw] &&
                draw.NativeMetadata.Any(static rule => rule is ProvingGroundBellBillboardMetadata))
            {
                return "The Bell billboard cannot inherit a parent transform.";
            }
        }
        if (composition is null or PspLevelCompositionMetadata { SkySceneName: null })
        {
            return main && !sky ? validateLayers?.Invoke(usedMeshes) : "The selected park requires terrain without a sky.";
        }
        return main && sky ? validateLayers?.Invoke(usedMeshes) : "Both main geometry and authored sky geometry are required.";
    }

    /// <summary>Validates one drawn primitive against the existing portable viewer projection.</summary>
    /// <param name="document">The material/image domains.</param>
    /// <param name="primitive">A reachable nonempty draw.</param>
    /// <param name="composition">The owning park composition, or null for a standalone THAW main scene.</param>
    /// <param name="token">Cancels bounded corner checks.</param>
    /// <returns>A refusal for effects that the native copy would otherwise discard.</returns>
    private static string? PrimitiveReason(ModelDocument document, ModelPrimitive primitive, NativeRenderMetadata? composition, CancellationToken token)
    {
        if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Skin is not null
            || primitive.MorphTargets is { Count: > 0 })
        {
            return "Animated park geometry retains the compatibility viewer.";
        }
        var bellBillboard = composition is null && primitive.NativeMetadata is [ProvingGroundBellBillboardMetadata] &&
                            document.NativeSource is XbxSceneNativeSource { IsProvingGroundPs3Park: true } or
                                XbxSceneNativeSource { IsProvingGroundXenBell: true };
        if (!bellBillboard && (primitive.NativeMetadata.Count > 1 || primitive.NativeMetadata.Any(static value =>
                value is not PsxSkyRenderMetadata { SkyColor: null, LayerIndex: 0 })))
        {
            return "The prepared park contains an unsupported primitive or sky rule.";
        }
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var vertex = primitive.Vertices[index];
            if (vertex.PsxPacketColor is not null || vertex.PsxDynamicLighting is not null
                || vertex.PsxUntexturedBlendRate is not null || vertex.PsxPrimitiveFlags != Vector3.Zero
                || vertex.TextureWibble is not null || vertex.ColourPulseChannel != 0)
            {
                return "The prepared park contains unsupported per-corner animation or shading.";
            }
        }
        if ((uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
        {
            return "A drawn park primitive has no prepared material.";
        }
        var material = document.Materials[primitive.MaterialIndex];
        if (composition is null)
        {
            if (document.NativeSource is XbxSceneNativeSource { IsConsoleHavokPark: true } &&
                ConsoleHavokLevelCollision.IsOverlay(document, primitive, material))
            {
                return null;
            }
            return document.NativeSource switch
            {
                XbxSceneNativeSource { IsP8XenPark: true } => P8XenParkSceneAdapter.CheckMaterial(material),
                XbxSceneNativeSource { IsP8Ps3Park: true } => P8Ps3ParkSceneAdapter.CheckBaseMaterial(document, primitive.MaterialIndex),
                XbxSceneNativeSource { IsProvingGroundPs3Park: true } or XbxSceneNativeSource { IsProvingGroundPs3Prop: true } =>
                    ProvingGroundPs3ParkSceneAdapter.CheckBaseMaterial(document, primitive.MaterialIndex),
                XbxSceneNativeSource { IsProvingGroundXenPark: true } or XbxSceneNativeSource { IsProvingGroundXenProp: true } =>
                    ProvingGroundXenParkSceneAdapter.CheckBaseMaterial(document, primitive.MaterialIndex),
                _ => ThawXenParkSceneAdapter.CheckBaseMaterial(document, primitive.MaterialIndex)
            };
        }
        // The people of a level are built with the kit that is made for the PS2.
        if (!material.Unlit || material.NativeMetadata.Any(static value => value is not (XbxMaterialRenderMetadata or Ps2GsRenderMetadata)))
        {
            return "The prepared park contains unsupported lighting or material behavior.";
        }
        if (material.TextureIndex is { } image && ((uint)image >= (uint)document.Textures.Count
            || document.Textures[image].PngBytes is not { Length: > 0 }
            || (composition is not PspLevelCompositionMetadata && document.Textures[image].NativePspMipLevels is not null)))
        {
            return "A drawn park material requires a prepared level-zero PNG.";
        }
        return null;
    }

    /// <summary>Matches the existing GLB viewer's portable COLOR_0 while preserving every corner and UV.</summary>
    /// <param name="primitive">The borrowed prepared corner domain; its raw Xbox colors remain unchanged.</param>
    /// <param name="token">Cancels before copying each bounded vertex batch.</param>
    /// <returns>Owned by the receiving primitive; no texture or source callbacks occur.</returns>
    /// <remarks>
    /// The ordinary GLB layout passes in-range color through. Its overbright layout clamps COLOR_0 and carries raw
    /// values separately; the current viewer uses the portable lane when PSX packet-valid flags are absent.
    /// </remarks>
    private static IEnumerable<SceneVertex> Vertices(ModelPrimitive primitive, CancellationToken token)
    {
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var vertex = primitive.Vertices[index];
            var color = vertex.Color;
            if (!float.IsFinite(color.X) || !float.IsFinite(color.Y) || !float.IsFinite(color.Z) || !float.IsFinite(color.W))
            {
                throw new InvalidDataException("Nonfinite park vertex color.");
            }
            yield return new SceneVertex(vertex.Position, vertex.Normal, Vector4.Clamp(color, Vector4.Zero, Vector4.One),
                PortableTexCoord(vertex.TexCoord));
        }
    }

    /// <summary>Matches the compatibility writer's SharpGLTF material sanitizer without changing the source UVs.</summary>
    /// <param name="value">An original primary or secondary texture-coordinate pair.</param>
    /// <returns>The unchanged finite pair, or zero for the entire pair when either component is nonfinite.</returns>
    /// <remarks>SharpGLTF 1.0.6 MeshBuilder uses this rule before emitting either portable vertex layout.</remarks>
    private static Vector2 PortableTexCoord(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) ? value : Vector2.Zero;
}
