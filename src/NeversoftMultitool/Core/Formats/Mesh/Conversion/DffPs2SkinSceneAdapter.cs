using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the complete selected-file PS2 skin program for an application-owned native draw route.</summary>
internal static class DffPs2SkinSceneAdapter
{
    private const string RouteMarker = "{\"neversoftPs2SkinSlot0\":1}";
    // The corresponding palette was sampled from the retail skater at this time.
    internal const double SkaterIdleThumbnailSeconds = 0.799999475479126;

    /// <summary>Identifies only the exact scene contract emitted by this adapter; it is not ordinary PBR content.</summary>
    internal static bool UsesNativeRoute(SharedDocument scene) =>
        string.Equals(scene.ExtrasJson, RouteMarker, StringComparison.Ordinal);

    /// <summary>Admits the prepared skin's rest pose for a model tile when no animation was imported.</summary>
    internal static bool CanCaptureRestThumbnail(SharedDocument scene) =>
        UsesNativeRoute(scene) && scene.Animations.Count == 0;

    /// <summary>Requires the qualified source skin and the original idle clip to cover the selected pose.</summary>
    internal static bool CanCaptureIdleThumbnail(SharedDocument scene) =>
        UsesNativeRoute(scene) && scene.Animations.Count == 1 &&
        scene.Animations[0].Name == Thps3SkaterIdleSource.ClipName &&
        scene.Animations[0].DurationSeconds >= SkaterIdleThumbnailSeconds;

    /// <summary>Copies original triangles, palette, clips and raw GS material inputs without a GLB approximation.</summary>
    /// <param name="document">Stable parser/writer source.</param>
    /// <param name="sourceIdentity">Exact caller-owned occurrence label, not a source lease.</param>
    /// <param name="scene">Independent native input on success.</param>
    /// <param name="reason">A capability refusal, or null.</param>
    /// <param name="token">Cancels source checks, pixel expansion and copying before publication.</param>
    /// <returns>True only after the whole selected-file program is prepared.</returns>
    /// <remarks>All source ancestry, palette and clip checks remain unchanged. AF02 is retained without external merge requests.
    /// Work is linear in source geometry, skin, animation and used pixels, plus existing BinMesh corner lookup costs;
    /// memory owns one complete scene and one expanded PNG per distinct used raster. There is no external I/O here.</remarks>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = DffSkinnedSceneAdapter.UnsupportedReason(document, token, sourceCoordinateRoot: true) ??
            DdmNeutralSceneAdapter.SourceSkinnedDffGeometryUnsupportedReason(document, token);
        if (reason is not null)
        {
            return false;
        }
        var source = (RenderWareDffNativeSource)document.NativeSource!;
        reason = DffPs2SkinMaterialAdmission.Check(document, source, out var originals, out var rasters, token);
        if (reason is not null || !DffBinMeshPrimitiveOrder.TryCreate(document, true, out var orders, out reason,
            token, validateWithoutBinMesh: true, sourceOpaqueProgram: true))
        {
            return false;
        }
        var images = new List<SceneImage>();
        var samplers = new List<SceneSampler>();
        var imageIndices = new Dictionary<RwPs2NativeTexture, int>(ReferenceEqualityComparer.Instance);
        var materials = new List<SceneMaterial>(originals.Length);
        for (var index = 0; index < originals.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var original = originals[index];
            SceneTextureBinding? binding = null;
            if (rasters[index] is { } raster)
            {
                if (!imageIndices.TryGetValue(raster, out var image))
                {
                    image = images.Count;
                    images.Add(ExpandImage(raster, token));
                    imageIndices.Add(raster, image);
                }
                var sampler = original.TextureSampler!;
                var filter = sampler.FilterMode == 1 ? SceneTextureFilter.Nearest : SceneTextureFilter.Linear;
                binding = new SceneTextureBinding(image, samplers.Count);
                samplers.Add(new SceneSampler(sampler.AddressU == 1 ? SceneTextureWrap.Repeat : SceneTextureWrap.ClampToEdge,
                    sampler.AddressV == 1 ? SceneTextureWrap.Repeat : SceneTextureWrap.ClampToEdge, filter, filter));
            }
            materials.Add(new SceneMaterial(document.Materials[index].Name,
                new Vector4(original.R, original.G, original.B, original.A) / 255f, binding,
                SceneAlphaMode.Opaque, doubleSided: true, unlit: true));
        }
        var mesh = document.Meshes[0];
        var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
        foreach (var (primitiveIndex, indices) in orders![0])
        {
            token.ThrowIfCancellationRequested();
            var primitive = mesh.Primitives[primitiveIndex];
            var vertices = new SceneVertex[primitive.Vertices.Length];
            for (var index = 0; index < vertices.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var vertex = primitive.Vertices[index];
                // The selected non-prelit instancer writes FF000000, not the compatibility writer's white fallback.
                vertices[index] = new SceneVertex(vertex.Position, vertex.Normal, new Vector4(0, 0, 0, 1), vertex.TexCoord);
            }
            primitives.Add(new ScenePrimitive(primitive.Name, vertices, indices, primitive.MaterialIndex,
                SceneColorEncoding.UnsignedByteNormalized,
                skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(primitive.Skin!, token)));
        }
        var meshNodes = document.Nodes.Select(static node =>
            new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)).ToArray();
        var (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes, NeutralSceneCopy.Scenes(document), token);
        var result = new SharedDocument("DFF", document.Name, scenes, nodes, [new SceneMesh(mesh.Name, primitives)],
            materials, images, samplers, skins: skins,
            animations: DffSkaAnimationAdmission.Copy(document, nodes.Length - document.Skeletons[0].Bones.Count, token),
            sourceIdentity: sourceIdentity, extrasJson: RouteMarker);
        SceneValidation.Validate(result, token);
        token.ThrowIfCancellationRequested();
        scene = result;
        return true;
    }

    /// <summary>Expands source components using the established TEXA defaults, preserving zero alpha and GS byte ranges.</summary>
    /// <param name="raster">Independent raw source pixels; no legacy alpha repair has occurred.</param>
    /// <param name="token">Cancels every pixel before encoded image publication.</param>
    /// <returns>Lossless RGBA bytes in a PNG transport; the draw route must sample UNorm without sRGB decoding.</returns>
    private static SceneImage ExpandImage(RwPs2NativeTexture raster, CancellationToken token)
    {
        var pixels = raster.Pixels.ToArray();
        if (raster.ComponentEncoding == RwPs2TextureComponentEncoding.Rgb5A1)
        {
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                token.ThrowIfCancellationRequested();
                if (pixels[offset] > 31 || pixels[offset + 1] > 31 || pixels[offset + 2] > 31 || pixels[offset + 3] > 1)
                {
                    throw new InvalidDataException("PS2 source components are outside RGB5A1.");
                }
                pixels[offset] <<= 3;
                pixels[offset + 1] <<= 3;
                pixels[offset + 2] <<= 3;
                pixels[offset + 3] = (byte)(pixels[offset + 3] * 128);
            }
        }
        token.ThrowIfCancellationRequested();
        var png = ImageWriter.WritePngToMemory(raster.Width, raster.Height, pixels);
        token.ThrowIfCancellationRequested();
        return new SceneImage(raster.Name, png);
    }
}
