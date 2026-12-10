// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks prepared PSX v6 texture admission without files, texture resolution, or graphics resources.</summary>
public sealed class PsxV6TexturedStaticSceneAdapterTests
{
    private const string Identity = "archive:17::occurrence:3::same.PSX";
    private const uint FirstHash = 0x11111111;
    private const uint SecondHash = 0x22222222;
    private static readonly int[] TriangleIndices = [2, 0, 1];

    [Theory]
    [InlineData(0f)]
    [InlineData(128f / 255f)]
    [InlineData(1f)]
    public void SharedDisplayProgramRetainsTheAdmittedCutoutAndSampler(float cutoff)
    {
        var source = Fixture(true);
        source.Materials[0].AlphaCutoff = cutoff;
        var baseline = Adapt(source);
        var scene = PsxGpuProgramWriter.AttachDisplay(baseline);

        Assert.Empty(ScenePs1GpuValidation.Check(scene));
        Assert.Equal(baseline.Materials[0].Texture, scene.Materials[0].Texture);
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[0].AlphaMode);
        Assert.Equal(cutoff, scene.Materials[0].AlphaCutoff);
        Assert.False(scene.Materials[0].DoubleSided);
        Assert.True(scene.Materials[1].DoubleSided);
        Assert.Equal(ScenePs1GpuSurfaceKind.Display, scene.Materials[0].Source?.Ps1Gpu?.Kind);
        Assert.Same(baseline.Meshes[0], scene.Meshes[0]);
    }

    /// <summary>Retains independently owned material, image, sampler, geometry and provenance domains in source order.</summary>
    /// <param name="masked">Whether the second image and its first material retain explicit cutout coverage.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvedTexturesRetainOrderSamplingUvsMetadataAndOwnership(bool masked)
    {
        var source = Fixture(masked);
        var originals = source.Meshes[0].Primitives;
        var firstVertices = originals[0].Vertices.ToArray();
        var secondVertices = originals[1].Vertices.ToArray();
        var firstPng = source.Textures[0].PngBytes!.ToArray();
        var secondPng = source.Textures[1].PngBytes!.ToArray();
        var transform = source.Nodes[0].Transform;
        var scene = Adapt(source);

        Assert.Equal("PSX", scene.SourceFormat);
        Assert.Equal(Identity, scene.SourceIdentity);
        Assert.Equal(2, scene.Materials.Count);
        Assert.Equal(2, scene.Images.Count);
        Assert.Equal(2, scene.Samplers.Count);
        Assert.Equal(new SceneTextureBinding(1, 1), scene.Materials[0].Texture);
        Assert.Equal(new SceneTextureBinding(0, 0), scene.Materials[1].Texture);
        Assert.Equal(masked ? SceneAlphaMode.Mask : SceneAlphaMode.Opaque, scene.Materials[0].AlphaMode);
        Assert.Equal(.5f, scene.Materials[0].AlphaCutoff);
        Assert.False(scene.Materials[0].DoubleSided);
        Assert.True(scene.Materials[1].DoubleSided);
        Assert.True(scene.Materials[0].Unlit);
        Assert.Equal(Vector4.One, scene.Materials[0].BaseColor);
        Assert.Equal("same", scene.Images[0].Name);
        Assert.Equal("same", scene.Images[1].Name);
        Assert.Equal(firstPng, scene.Images[0].CopyContent());
        Assert.Equal(secondPng, scene.Images[1].CopyContent());
        Assert.Equal(new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.ClampToEdge,
            SceneTextureFilter.Nearest, SceneTextureFilter.Nearest), scene.Samplers[0]);
        Assert.Equal(new SceneSampler(SceneTextureWrap.MirroredRepeat, SceneTextureWrap.Repeat), scene.Samplers[1]);
        Assert.Equal(transform, scene.Nodes[0].LocalTransform);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(2, primitives.Count);
        AssertCorners(firstVertices, primitives[0]);
        AssertCorners(secondVertices, primitives[1]);
        Assert.Equal(0, primitives[0].MaterialIndex);
        Assert.Equal(1, primitives[1].MaterialIndex);
        using (var imageMetadata = JsonDocument.Parse(scene.Images[0].ExtrasJson!))
        {
            Assert.Equal(FirstHash, imageMetadata.RootElement.GetProperty("neversoftNativeChecksum").GetUInt32());
        }
        using (var materialMetadata = JsonDocument.Parse(scene.Materials[0].ExtrasJson!))
        {
            var metadata = materialMetadata.RootElement.GetProperty("neversoftSource");
            Assert.Equal("material", metadata.GetProperty("domain").GetString());
            Assert.Equal(0, metadata.GetProperty("index").GetInt32());
        }
        using (var documentMetadata = JsonDocument.Parse(scene.ExtrasJson!))
        {
            var metadata = documentMetadata.RootElement.GetProperty("neversoftPsxV6");
            Assert.Equal(1, metadata.GetProperty("version").GetInt32());
            Assert.Equal(6, metadata.GetProperty("sourceVersion").GetInt32());
        }
        PsxV6StaticSceneAdapter.ValidateScene(scene, TestContext.Current.CancellationToken);

        source.Textures[0].PngBytes![0] = 0;
        source.Textures[1].PngBytes![0] = 0;
        originals[0].Vertices[0] = firstVertices[0] with { Position = new Vector3(99), PsxDynamicLighting = true };
        originals[1].Indices[0] = 0;
        source.Materials[0].TextureIndex = 0;
        source.Materials[0].AlphaCutoff = .9f;
        source.Materials[1].BaseColor = Vector4.Zero;
        source.Textures.Clear();
        source.Nodes.Clear();
        Assert.Equal(firstPng, scene.Images[0].CopyContent());
        Assert.Equal(secondPng, scene.Images[1].CopyContent());
        AssertCorners(firstVertices, primitives[0]);
        AssertCorners(secondVertices, primitives[1]);
        Assert.Equal(new SceneTextureBinding(1, 1), scene.Materials[0].Texture);
        Assert.Equal(.5f, scene.Materials[0].AlphaCutoff);
        Assert.Equal(Vector4.One, scene.Materials[1].BaseColor);
        Assert.Equal(transform, scene.Nodes[0].LocalTransform);
    }

    /// <summary>Preserves literal cutout alpha and its comparison boundary without converting it to blending or opaque coverage.</summary>
    /// <param name="cutoff">An exact endpoint or texel boundary from the supported inclusive cutoff domain.</param>
    /// <remarks>This checks the portable descriptor and pixels, not rendered shader coverage.</remarks>
    [Theory]
    [InlineData(0f)]
    [InlineData(128f / 255f)]
    [InlineData(1f)]
    public void CutoutRetainsOriginalAlphaTexelsAndExactCutoff(float cutoff)
    {
        var source = Fixture(true);
        source.Materials[0].AlphaCutoff = cutoff;
        var png = source.Textures[1].PngBytes!.ToArray();
        var scene = Adapt(source);
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[0].AlphaMode);
        Assert.Equal(cutoff, scene.Materials[0].AlphaCutoff);
        Assert.Equal(png, scene.Images[1].CopyContent());
        using var input = new MemoryStream(scene.Images[1].CopyContent(), false);
        var decoded = ImageFrameDecoder.Decode(input, 4, 4, TestContext.Current.CancellationToken);
        Assert.Equal(4, decoded.Width);
        Assert.Equal(1, decoded.Height);
        Assert.Equal(new byte[] { 241, 17, 3, 0, 5, 239, 31, 127, 11, 47, 227, 128, 223, 197, 13, 255 },
            decoded.Pixels.ToArray());
        Assert.Equal(png, source.Textures[1].PngBytes);
    }

    /// <summary>Refuses unresolved, unsupported or inconsistent prepared surfaces without reopening or mutating the original source.</summary>
    /// <param name="defect">A retained image, binding, native face or alpha declaration outside the static profile.</param>
    [Theory]
    [InlineData("missing-png")]
    [InlineData("corrupt-png")]
    [InlineData("truncated-png")]
    [InlineData("missing-checksum")]
    [InlineData("wrong-checksum")]
    [InlineData("zero-face-hash")]
    [InlineData("unresolved-face-hash")]
    [InlineData("textured-without-payload")]
    [InlineData("payload-without-textured")]
    [InlineData("unreferenced-binding")]
    [InlineData("invalid-binding")]
    [InlineData("opaque-with-alpha")]
    [InlineData("blend")]
    [InlineData("semi-transparent")]
    [InlineData("semi-transparent-flag")]
    [InlineData("authored-mips")]
    [InlineData("unknown-wrap")]
    [InlineData("mask-nan")]
    public void UnsupportedPreparedSurfacesRetainCompatibility(string defect)
    {
        var source = Fixture(defect == "mask-nan", defect);
        var texture = source.Textures[1];
        switch (defect)
        {
            case "missing-png": source.Textures[1] = Texture(SecondHash, null); break;
            case "corrupt-png": source.Textures[1] = Texture(SecondHash, [1, 2, 3]); break;
            case "truncated-png": source.Textures[1] = Texture(SecondHash, Png(false)[..40]); break;
            case "missing-checksum": source.Textures[1] = Texture(null, texture.PngBytes); break;
            case "wrong-checksum": source.Textures[1] = Texture(0x33333333, texture.PngBytes); break;
            case "unreferenced-binding":
                source.Materials[0].TextureIndex = 0;
                source.Materials.Add(new RenderMaterial { Name = "same", TextureIndex = 1 });
                break;
            case "invalid-binding": source.Materials[0].TextureIndex = 2; break;
            case "opaque-with-alpha": source.Textures[1] = Texture(SecondHash, Png(true)); break;
            case "blend": source.Materials[0].AlphaMode = ModelAlphaMode.Blend; break;
            case "authored-mips": texture.NativePspMipLevels = [new PspGeMeshTextureMip(2, 1, new byte[8])]; break;
            case "unknown-wrap":
                source.Textures[1] = new ModelTexture
                {
                    Name = "same", NativeChecksum = SecondHash, PngBytes = texture.PngBytes, WrapU = (ModelTextureWrap)99
                };
                break;
            case "mask-nan": source.Materials[0].AlphaCutoff = float.NaN; break;
            case "zero-face-hash":
            case "unresolved-face-hash":
            case "textured-without-payload":
            case "payload-without-textured":
            case "semi-transparent":
            case "semi-transparent-flag": break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        AssertRejected(source);
    }

    /// <summary>Rechecks immutable image, sampler and coverage declarations rather than trusting earlier source admission.</summary>
    /// <param name="defect">An invalid binding or unsupported retained texture behavior.</param>
    [Theory]
    [InlineData("image-index")]
    [InlineData("sampler-index")]
    [InlineData("uv-set")]
    [InlineData("uv-transform")]
    [InlineData("mip-filter")]
    [InlineData("authored-mip")]
    [InlineData("opaque-with-alpha")]
    [InlineData("blend")]
    [InlineData("cutoff-nan")]
    public void SharedSurfaceDescriptorsCannotBypassAdmission(string defect)
    {
        var scene = Adapt(Fixture(true));
        var materials = scene.Materials.ToArray();
        var images = scene.Images.ToArray();
        var samplers = scene.Samplers.ToArray();
        var binding = materials[0].Texture!.Value;
        var alphaMode = materials[0].AlphaMode;
        var cutoff = materials[0].AlphaCutoff;
        switch (defect)
        {
            case "image-index": binding = binding with { ImageIndex = images.Length }; break;
            case "sampler-index": binding = binding with { SamplerIndex = samplers.Length }; break;
            case "uv-set": binding = binding with { TextureCoordinateSet = 1 }; break;
            case "uv-transform": binding = binding with { Transform = new SceneTextureTransform(Vector2.One, Vector2.One) }; break;
            case "mip-filter": samplers[1] = samplers[1] with { MinFilter = SceneTextureFilter.LinearMipmapLinear }; break;
            case "authored-mip":
                images[1] = new SceneImage(images[1].Name, images[1].CopyContent(), images[1].ExtrasJson,
                    [new SceneImageMipLevel(2, 1, Convert.FromHexString(
                        "89504E470D0A1A0A0000000D4948445200000002000000010806000000F4227F8A0000001149444154789C63F828C8FC9FF5BDFC7F00113304170A4DA3C40000000049454E44AE426082"))]);
                break;
            case "opaque-with-alpha": alphaMode = SceneAlphaMode.Opaque; break;
            case "blend": alphaMode = SceneAlphaMode.Blend; break;
            case "cutoff-nan": cutoff = float.NaN; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        var material = materials[0];
        materials[0] = new SceneMaterial(material.Name, material.BaseColor, binding, alphaMode, cutoff,
            material.DoubleSided, material.Unlit, material.ExtrasJson);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(
            Rebuild(scene, materials, images, samplers), TestContext.Current.CancellationToken));
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[0].AlphaMode);
        Assert.Equal(.5f, scene.Materials[0].AlphaCutoff);
        Assert.Empty(scene.Images[1].MipLevels);
    }

    /// <summary>Does not misclassify opaque loader draw-toggle bits as semi-transparent source blending.</summary>
    /// <param name="flags">Native draw or blend-rate bits with the semi-transparent bit explicitly absent.</param>
    [Theory]
    [InlineData((ushort)0x0080)]
    [InlineData((ushort)0x0180)]
    public void OpaqueDrawBitsWithoutSemiTransparencyRemainEligible(ushort flags)
    {
        var source = Fixture(false, opaqueFlags: flags);
        var scene = Adapt(source);
        Assert.Equal(SceneAlphaMode.Opaque, scene.Materials[0].AlphaMode);
        Assert.Equal(new SceneTextureBinding(1, 1), scene.Materials[0].Texture);
    }

    /// <summary>Propagates exact pre-cancellation through source admission and descriptor validation without changing prepared inputs.</summary>
    [Fact]
    public void CancellationDoesNotPublishOrMutatePreparedTextures()
    {
        var source = Fixture(true);
        var png = source.Textures[1].PngBytes!.ToArray();
        var scene = Adapt(source);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        var sourceError = Assert.Throws<OperationCanceledException>(() => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(
            source, Identity, out _, out _, token));
        var sceneError = Assert.Throws<OperationCanceledException>(() => PsxV6StaticSceneAdapter.ValidateScene(scene, token));
        Assert.Equal(token, sourceError.CancellationToken);
        Assert.Equal(token, sceneError.CancellationToken);
        Assert.Equal(png, source.Textures[1].PngBytes);
        Assert.Equal(png, scene.Images[1].CopyContent());
    }

    /// <summary>Creates two prepared image occurrences with reversed native hashes and material bindings, independent of duplicate labels.</summary>
    /// <param name="masked">Whether the second prepared image uses explicit alpha cutout coverage.</param>
    /// <param name="effect">An optional deliberately inconsistent or unsupported first native face declaration.</param>
    /// <param name="opaqueFlags">Extra opaque loader bits, kept separate from the semi-transparent bit.</param>
    /// <returns>An entirely in-memory source whose resolver throws if admission attempts additional texture I/O.</returns>
    private static ModelDocument Fixture(bool masked, string? effect = null, ushort opaqueFlags = 0)
    {
        var face = new PsxFace
        {
            IsTextured = effect != "payload-without-textured",
            Flags = (ushort)((effect == "textured-without-payload" ? 0 : PsxFaceFlags.TexturePayload) |
                opaqueFlags | (effect == "semi-transparent-flag" ? PsxFaceFlags.SemiTransparent : 0)),
            IsSemiTransparent = effect == "semi-transparent",
            TextureHash = effect switch
            {
                "zero-face-hash" => 0,
                "unresolved-face-hash" => 0x33333333,
                _ => SecondHash
            }
        };
        var native = new PsxMeshFile
        {
            Version = 6, Objects = [], MeshNameHashes = [], TextureHashes = [SecondHash, FirstHash],
            Meshes = [new PsxMesh
            {
                Vertices = [new PsxVertex { Type = 0 }], Normals = [],
                Faces = [face, new PsxFace { IsTextured = true, Flags = PsxFaceFlags.TexturePayload, TextureHash = FirstHash }]
            }]
        };
        var source = new ModelDocument
        {
            Name = "same", SourceKind = ModelSourceKind.Psx, PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(native,
                _ => throw new InvalidOperationException("Prepared native admission must not reopen the texture resolver."), null)
        };
        source.Textures.Add(new ModelTexture
        {
            Name = "same", NativeChecksum = FirstHash, PngBytes = Png(false),
            WrapU = ModelTextureWrap.Repeat, WrapV = ModelTextureWrap.ClampToEdge, NearestFilter = true
        });
        source.Textures.Add(Texture(SecondHash, Png(masked)));
        source.Materials.Add(new RenderMaterial
        {
            Name = "same", TextureIndex = 1, AlphaMode = masked ? ModelAlphaMode.Mask : ModelAlphaMode.Opaque,
            AlphaCutoff = .5f, DoubleSided = false
        });
        source.Materials.Add(new RenderMaterial { Name = "same", TextureIndex = 0, DoubleSided = true });
        var mesh = new ModelMesh { Name = "same" };
        mesh.Primitives.Add(Primitive(0, 0));
        mesh.Primitives.Add(Primitive(1, 2));
        source.Meshes.Add(mesh);
        source.Nodes.Add(new ModelNode { Name = "same", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(7, -3, 5) });
        var scene = new ModelScene { Name = "same" };
        scene.RootNodeIndices.Add(0);
        source.Scenes.Add(scene);
        return source;
    }

    /// <summary>Creates one explicitly source-unlit triangle with UVs outside the unit square to detect unwanted normalization.</summary>
    /// <param name="materialIndex">The exact index in the original material domain.</param>
    /// <param name="offset">A distinct object-space horizontal offset for the second occurrence.</param>
    /// <returns>A triangle retaining the specified winding, split corners and material identity.</returns>
    private static ModelPrimitive Primitive(int materialIndex, float offset) => new()
    {
        Name = "same", MaterialIndex = materialIndex, Indices = [2, 0, 1],
        Vertices =
        [
            new ModelVertex(new Vector3(offset, 0, 0), Vector3.UnitZ, new Vector4(.25f, .5f, .75f, 1),
                new Vector2(-.25f, 1.25f)) { PsxDynamicLighting = false },
            new ModelVertex(new Vector3(offset + 1, 0, 0), Vector3.UnitZ, Vector4.One,
                new Vector2(2, .125f)) { PsxDynamicLighting = false },
            new ModelVertex(new Vector3(offset, 1, 0), Vector3.UnitZ, Vector4.One,
                new Vector2(.5f, -.5f)) { PsxDynamicLighting = false }
        ]
    };

    /// <summary>Creates one prepared texture with exact native identity and a distinct sampling policy.</summary>
    /// <param name="hash">The native checksum, or null for a deliberately unresolved fixture.</param>
    /// <param name="png">The borrowed prepared PNG array, or null for a missing resource.</param>
    /// <returns>A texture declaration without source lookup or generated mip levels.</returns>
    private static ModelTexture Texture(uint? hash, byte[]? png) => new()
    {
        Name = "same", NativeChecksum = hash, PngBytes = png,
        WrapU = ModelTextureWrap.MirroredRepeat, WrapV = ModelTextureWrap.Repeat
    };

    /// <summary>Returns independently encoded four-pixel RGBA8 PNG literals with known RGB and alpha samples.</summary>
    /// <param name="hasAlpha">Selects alpha values 0, 127, 128, 255 instead of four opaque samples.</param>
    /// <returns>A fresh bounded encoded array owned by the synthetic source.</returns>
    /// <remarks>The literals were encoded with filter-zero scanlines, zlib and independent PNG chunk CRCs, without the production PNG exporter.</remarks>
    private static byte[] Png(bool hasAlpha) => Convert.FromHexString(hasAlpha
        ? "89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001949444154789C63F828C8CCC0FA5EBE9E5BFF71C3FDA3BCFF0130CF06E53BAF0E820000000049454E44AE426082"
        : "89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001A49444154789C63F828C8FC9FF5BDFC7F6EFDC7FFEF1FE5FD0F0044BD08E35AAC20E50000000049454E44AE426082");

    /// <summary>Checks exact source corner order, winding, UVs and typed unlit attribution in one retained primitive.</summary>
    /// <param name="expected">The original source corners before source mutation.</param>
    /// <param name="actual">The independently owned immutable scene primitive.</param>
    private static void AssertCorners(ModelVertex[] expected, ScenePrimitive actual)
    {
        Assert.Equal(TriangleIndices, actual.Indices);
        Assert.Equal(expected.Length, actual.Vertices.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].Position, actual.Vertices[index].Position);
            Assert.Equal(expected[index].Normal, actual.Vertices[index].Normal);
            Assert.Equal(expected[index].Color, actual.Vertices[index].Color);
            Assert.Equal(expected[index].TexCoord, actual.Vertices[index].TexCoord);
        }
        var lighting = Assert.Single(actual.Attributes);
        Assert.Equal(PsxV6SceneAdapter.DynamicLightingSemantic, lighting.Semantic);
        Assert.Equal(SceneAttributeDomain.Vertex, lighting.Domain);
        Assert.Equal(SceneAttributeComponentType.UInt8, lighting.ComponentType);
        Assert.Equal(expected.Length, lighting.Count);
        Assert.Equal(1, lighting.Components);
        Assert.Equal(1, lighting.ByteStride);
        Assert.False(lighting.Normalized);
        Assert.Equal(new byte[expected.Length], lighting.CopyContent());
    }

    /// <summary>Requires an explicit refusal while checking original geometry and prepared image storage remain unchanged.</summary>
    /// <param name="source">A deliberately unsupported complete source document.</param>
    private static void AssertRejected(ModelDocument source)
    {
        var primitive = source.Meshes[0].Primitives[0];
        var vertices = primitive.Vertices.ToArray();
        var indices = primitive.Indices.ToArray();
        var firstPng = source.Textures[0].PngBytes!.ToArray();
        var secondPng = source.Textures[1].PngBytes?.ToArray();
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(vertices, primitive.Vertices);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(firstPng, source.Textures[0].PngBytes);
        Assert.Equal(secondPng, source.Textures[1].PngBytes);
    }

    /// <summary>Admits a prepared fixture with exact caller identity and no compatibility fallback.</summary>
    /// <param name="source">The synthetic source document whose retained domains must all qualify.</param>
    /// <returns>The independently owned scene returned by the actual source adapter.</returns>
    private static SharedModelDocument Adapt(ModelDocument source)
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Null(reason);
        return scene;
    }

    /// <summary>Replaces only immutable texture domains while preserving geometry, identities and source classification.</summary>
    /// <param name="source">The successfully admitted baseline descriptor.</param>
    /// <param name="materials">Replacement surface declarations in original order.</param>
    /// <param name="images">Replacement image declarations in original order.</param>
    /// <param name="samplers">Replacement sampler declarations in original order.</param>
    /// <returns>A complete descriptor with the selected deliberate defect retained for validation.</returns>
    private static SharedModelDocument Rebuild(SharedModelDocument source, IEnumerable<SceneMaterial> materials,
        IEnumerable<SceneImage> images, IEnumerable<SceneSampler> samplers) =>
        new(source.SourceFormat, source.Name, source.Scenes, source.Nodes, source.Meshes, materials, images,
            samplers, source.Animations, source.DefaultSceneIndex, source.SourceIdentity, source.ExtrasJson,
            source.Skins, source.Diagnostics, source.Units, source.SourceBasis, source.NativeStates,
            source.LayerSets, source.Palettes, source.Cameras);
}
