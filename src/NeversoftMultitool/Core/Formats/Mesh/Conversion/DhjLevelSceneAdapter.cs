// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies a prepared DHJ handset course and its separate camera-following sky into the native scene contract.</summary>
/// <remarks>
/// The writer's action-zero/frame-zero placements, vertex streams and palette-keyed PNGs remain authoritative.
/// MBAC clockwise fronts are converted to Shared counter-clockwise triangle indices.
/// No input is reopened or retained here. Callers retain the original result and its source lease for provenance.
/// Half-alpha materials require the native host's ordinary encoded-display blending over an opaque backing.
/// Native lighting, specular and additive/subtractive materials remain refused rather than using their export approximation.
/// </remarks>
internal static class DhjLevelSceneAdapter
{
    internal const string SourceFormat = "DHJ J2ME level";
    internal const string RiderFormat = "DHJ J2ME rider (preview lighting)";

    /// <summary>Snapshots both prepared documents without changing source coordinates, placement identities or sampling.</summary>
    /// <param name="source">The complete stable result from the authored DHJ course writer.</param>
    /// <param name="identity">The exact source occurrence, independent of its display name.</param>
    /// <param name="scene">An owned complete composition, or null for a refused capability.</param>
    /// <param name="reason">The unsupported authored state, or null after successful admission.</param>
    /// <param name="token">Cancels bounded source checks and copying before publication.</param>
    /// <returns>True only when both world and sky have an admitted native representation.</returns>
    /// <exception cref="ArgumentNullException">The prepared result is null.</exception>
    /// <exception cref="ArgumentException">The occurrence identity is empty.</exception>
    /// <exception cref="InvalidDataException">A prepared graph or geometry index domain is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels preparation.</exception>
    /// <remarks>Time and owned space are linear in prepared geometry, graph and image bytes. No provider work occurs.</remarks>
    internal static bool TryAdapt(DhjSceneGeometryWriter.Result source, string identity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        scene = null;
        reason = null;
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        reason = SourceReason(source, token) ?? DocumentReason(source.Scene, false, token)
            ?? DocumentReason(source.Sky, true, token);
        if (reason is not null)
        {
            return false;
        }

        scene = Copy(source.Scene, source.Sky, SourceFormat, identity, reverseWinding: true, token);
        return true;
    }

    /// <summary>Admits the named riders' textured opaque rest meshes with portable Lambert lighting.</summary>
    internal static bool TryAdaptRider(ModelDocument document, string identity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = DocumentReason(document, false, token, rider: true);
        if (reason is not null)
        {
            return false;
        }

        // The rider catalog already supplied CCW geometry. The viewer light approximates the original light program.
        scene = Copy(document, null, RiderFormat, identity, reverseWinding: false, token);
        return true;
    }

    private static SharedDocument Copy(ModelDocument main, ModelDocument? skyDocument, string sourceFormat, string identity,
        bool reverseWinding, CancellationToken token)
    {
        var nodes = new List<SceneNode>();
        var meshes = new List<SceneMesh>();
        var materials = new List<SceneMaterial>();
        var images = new List<SceneImage>();
        var samplers = new List<SceneSampler>();
        var roots = new List<int>();
        Append(main, false);
        if (skyDocument is not null)
        {
            Append(skyDocument, true);
        }
        var candidate = new SharedDocument(sourceFormat, main.Name,
            [new SceneDefinition(main.Name, roots)], nodes, meshes, materials, images, samplers,
            sourceIdentity: identity);
        SceneValidation.Validate(candidate, token);
        token.ThrowIfCancellationRequested();
        return candidate;

        // Append the admitted document using fixed index offsets; sky roots establish the camera-following frame.
        // Each document is validated before offsets are applied: an invalid world reference must never alias a sky item.
        void Append(ModelDocument document, bool sky)
        {
            var nodeOffset = nodes.Count;
            var meshOffset = meshes.Count;
            var materialOffset = materials.Count;
            var imageOffset = images.Count;
            var documentRoots = NeutralSceneCopy.Scenes(document)[0].RootNodeIndices;
            var rootSet = documentRoots.ToHashSet();
            roots.AddRange(documentRoots.Select(index => checked(index + nodeOffset)));
            var copied = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
            images.AddRange(copied.Images);
            samplers.AddRange(copied.Samplers);
            foreach (var material in document.Materials)
            {
                token.ThrowIfCancellationRequested();
                SceneTextureBinding? texture = material.TextureIndex is { } image
                    ? new SceneTextureBinding(checked(image + imageOffset), checked(image + imageOffset)) : null;
                materials.Add(new SceneMaterial(material.Name, material.BaseColor, texture,
                    NeutralSceneCopy.Alpha(material.AlphaMode), material.AlphaCutoff, material.DoubleSided, material.Unlit));
            }
            foreach (var mesh in document.Meshes)
            {
                token.ThrowIfCancellationRequested();
                var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
                foreach (var primitive in mesh.Primitives)
                {
                    token.ThrowIfCancellationRequested();
                    // The writer retains empty prepared draws for provenance; they have no raster contribution.
                    if (primitive.Indices.Length != 0)
                    {
                        var indices = (int[])primitive.Indices.Clone();
                        if (reverseWinding)
                        {
                            for (var index = 0; index < indices.Length; index += 3)
                            {
                                if ((index & 1023) == 0)
                                {
                                    token.ThrowIfCancellationRequested();
                                }
                                (indices[index + 1], indices[index + 2]) = (indices[index + 2], indices[index + 1]);
                            }
                        }
                        var normalMode = primitive.HasGeneratedFaceNormals ? SceneNormalMode.Flat : SceneNormalMode.Vertex;
                        primitives.Add(new ScenePrimitive(primitive.Name, NeutralSceneCopy.Vertices(primitive, 0, null, token),
                            indices, checked(primitive.MaterialIndex + materialOffset), normalMode: normalMode));
                    }
                }
                meshes.Add(new SceneMesh(mesh.Name, primitives));
            }
            for (var index = 0; index < document.Nodes.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var node = document.Nodes[index];
                nodes.Add(new SceneNode(node.Name, node.Transform,
                    node.ChildNodeIndices.Select(child => checked(child + nodeOffset)),
                    node.MeshIndex is { } mesh ? checked(mesh + meshOffset) : null,
                    presentation: sky && rootSet.Contains(index) ? new SceneNodePresentation(isSky: true) : null));
            }
        }
    }

    /// <summary>Rejects raw authored effects which the portable material projection cannot represent faithfully.</summary>
    /// <param name="source">The prepared result retaining original model polygon flags.</param>
    /// <param name="token">Cancels between models and bounded polygon batches.</param>
    /// <returns>A capability refusal, or null when every loaded definition uses supported flags.</returns>
    /// <remarks>The conservative gate includes unplaced definitions; it never infers raw flags from a material label.</remarks>
    private static string? SourceReason(DhjSceneGeometryWriter.Result source, CancellationToken token)
    {
        if (source.Models.Length == 0 || source.Scene.NativeMetadata.Count != 1
            || source.Scene.NativeMetadata[0] is not DhjLevelCompositionMetadata || source.Sky.NativeMetadata.Count != 0)
        {
            return "The original DHJ course and separate sky preparation are required.";
        }
        foreach (var model in source.Models)
        {
            token.ThrowIfCancellationRequested();
            for (var index = 0; index < model.Data.Polygons.Length; index++)
            {
                if ((index & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                var flags = model.Data.Polygons[index].Material;
                // Index-zero keying, ordinary half-alpha and double-sided faces are the represented MBAC flags.
                if ((flags & ~0x13) != 0)
                {
                    return "DHJ native lighting, specular or additive/subtractive material behavior is not implemented.";
                }
            }
        }
        return null;
    }

    /// <summary>Checks each document's original index domains and refuses state that copying would discard.</summary>
    /// <param name="document">One borrowed world or sky document.</param>
    /// <param name="sky">Whether every draw must retain the authored camera-following sky role.</param>
    /// <param name="token">Cancels between nodes, images, materials and geometry batches.</param>
    /// <param name="rider">Admits named rider materials with opaque portable lighting.</param>
    /// <returns>A capability refusal, or null when the complete prepared document is supported.</returns>
    private static string? DocumentReason(ModelDocument document, bool sky, CancellationToken token, bool rider = false)
    {
        if (document.SourceKind != ModelSourceKind.Generic || document.NativeSource is not null
            || document.Skeletons.Count != 0 || document.Animations.Count != 0
            || document.PerspectiveCameras.Count != 0 || document.VisibilityGroups.Count != 0 || document.Scenes.Count > 1)
        {
            return rider ? "DHJ rider preview requires an ordinary static rest mesh."
                : "DHJ native preview requires the prepared static course pose and static sky.";
        }
        foreach (var root in NeutralSceneCopy.Scenes(document)[0].RootNodeIndices)
        {
            if ((uint)root >= (uint)document.Nodes.Count)
            {
                throw new InvalidDataException("Invalid DHJ scene root.");
            }
        }
        foreach (var node in document.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.MeshIndex is { } mesh && (uint)mesh >= (uint)document.Meshes.Count)
            {
                throw new InvalidDataException("Invalid DHJ node mesh.");
            }
            if (node.NativeMetadata.Count != 0)
            {
                return "DHJ prepared node behavior is unsupported.";
            }
            foreach (var child in node.ChildNodeIndices)
            {
                if ((uint)child >= (uint)document.Nodes.Count)
                {
                    throw new InvalidDataException("Invalid DHJ child node.");
                }
            }
        }
        foreach (var texture in document.Textures)
        {
            token.ThrowIfCancellationRequested();
            if (texture.PngBytes is not { Length: > 0 } || texture.NativePspMipLevels is not null
                || !texture.NearestFilter || texture.WrapU != ModelTextureWrap.ClampToEdge
                || texture.WrapV != ModelTextureWrap.ClampToEdge)
            {
                return "DHJ requires its prepared palette texture and authored nearest/clamp sampling.";
            }
        }
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.TextureIndex is { } image && (uint)image >= (uint)document.Textures.Count)
            {
                throw new InvalidDataException("Invalid DHJ material image.");
            }
            if (rider && material.AlphaMode != ModelAlphaMode.Opaque)
            {
                return "DHJ rider preview requires opaque source materials.";
            }
            if (material.TextureIndex is null || (!rider && !material.Unlit) || material.NativeMetadata.Count != 0
                || material.ProvingGroundWater is not null || material.ProvingGroundSkinLayers is not null)
            {
                return "DHJ requires its prepared textured materials without additional rendering extensions.";
            }
        }
        var hasDraw = false;
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count != 0)
            {
                return "DHJ prepared mesh behavior is unsupported.";
            }
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if ((uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
                {
                    throw new InvalidDataException("Invalid DHJ primitive material.");
                }
                var refusal = PrimitiveReason(primitive, sky, token);
                if (refusal is not null)
                {
                    return refusal;
                }
                hasDraw |= primitive.Indices.Length != 0;
            }
        }
        return hasDraw ? null : rider ? "DHJ rider preview requires rider geometry."
            : "Both prepared DHJ world geometry and authored sky geometry are required.";
    }

    /// <summary>Refuses unsupported corner/primitive extensions without altering winding or prepared normals.</summary>
    /// <param name="primitive">The original prepared draw.</param>
    /// <param name="sky">The required camera-relative role.</param>
    /// <param name="token">Cancels bounded corner and index checks.</param>
    /// <returns>A refusal when source behavior would be lost, otherwise null.</returns>
    private static string? PrimitiveReason(ModelPrimitive primitive, bool sky, CancellationToken token)
    {
        if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Skin is not null
            || primitive.MorphTargets is { Count: > 0 } || primitive.SecondaryTexCoords is not null
            || primitive.NdsNormalWords is not null || primitive.NdsNormalJoints is not null)
        {
            return "DHJ prepared geometry contains unsupported animation or vertex streams.";
        }
        if (sky ? primitive.NativeMetadata.Count != 1
            || primitive.NativeMetadata[0] is not PsxSkyRenderMetadata { LayerIndex: 0, SkyColor: null }
            : primitive.NativeMetadata.Count != 0)
        {
            return "DHJ world and sky draw roles must remain separate without additional primitive behavior.";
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
                return "DHJ prepared vertices contain unsupported shading or animation.";
            }
        }
        if (primitive.Indices.Length % 3 != 0)
        {
            throw new InvalidDataException("Invalid DHJ triangle index count.");
        }
        for (var index = 0; index < primitive.Indices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            if ((uint)primitive.Indices[index] >= (uint)primitive.Vertices.Length)
            {
                throw new InvalidDataException("Invalid DHJ vertex index.");
            }
        }
        return null;
    }
}
