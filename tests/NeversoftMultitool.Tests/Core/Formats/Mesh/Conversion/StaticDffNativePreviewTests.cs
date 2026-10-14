using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the static DFF boundary with synthetic sources and the independent generic GLB writer.</summary>
public sealed class StaticDffNativePreviewTests
{
    private static readonly Vector2[] ExpectedTexturedUvs = [new(-0.25f, 1.5f), new(1.25f, -0.5f), new(0.5f, 0.75f)];
    private static readonly Vector4[] ExpectedTexturedColors =
    [
        new(32 / 255f, 64 / 255f, 128 / 255f, 1),
        new(128 / 255f, 96 / 255f, 64 / 255f, 128 / 255f),
        new(3 / 255f, 2 / 255f, 1 / 255f, 0)
    ];
    /// <summary>Preserves material-local corner normals, portable surfaces and the writer's accumulated placement.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticGeometryMatchesGenericWriter(bool preserveNormals)
    {
        var source = Document(preserveNormals);
        source.Materials[0].BaseColor = new Vector4(0.25f, 0.5f, 0.75f, 1);
        source.Materials[0].AlphaMode = ModelAlphaMode.Mask;
        source.Materials[0].AlphaCutoff = 0.25f;
        source.Materials[0].DoubleSided = false;
        source.Materials.Add(new RenderMaterial
        {
            Name = "lit-blend", BaseColor = new Vector4(0.5f, 0.75f, 0.25f, 0.5f),
            AlphaMode = ModelAlphaMode.Blend, Unlit = false
        });
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitY)));
        source.Meshes[0].Primitives.Add(Primitive(1, Triangle(Vector3.UnitX)));
        source.Nodes.Clear();
        var parent = new ModelNode { Name = "parent", Transform = Matrix4x4.CreateTranslation(3, -2, 7) };
        parent.ChildNodeIndices.Add(1);
        source.Nodes.Add(parent);
        source.Nodes.Add(new ModelNode
        {
            Name = "child", MeshIndex = 0,
            Transform = Matrix4x4.CreateScale(2, 3, 4) * Matrix4x4.CreateRotationZ(0.3f)
        });
        var sourceScene = new ModelScene { Name = "scene" };
        sourceScene.RootNodeIndices.Add(0);
        source.Scenes.Add(sourceScene);
        var originalVertices = source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Vertices).ToArray();
        var originalIndices = source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Indices).ToArray();

        var preview = Adapt(source, "C:/synthetic/placed/static.DFF");
        var glb = GenericGlb(source);
        var generic = ModelRoot.ParseGLB(glb);
        var expectedNormals = generic.LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive =>
            {
                var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
                return primitive.GetIndices().Select(index => normals[(int)index]);
            }).ToArray();
        var actualNormals = CornerNormals(preview);
        Assert.Equal(expectedNormals.Length, actualNormals.Length);
        for (var index = 0; index < expectedNormals.Length; index++)
        {
            Assert.InRange(Vector3.Distance(expectedNormals[index], actualNormals[index]), 0, 0.00001f);
        }
        Assert.Equal(preserveNormals ? Vector3.UnitZ : Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ),
            preview.Meshes[0].Primitives[0].Vertices[0].Normal);
        Assert.Equal(Vector3.UnitX, preview.Meshes[0].Primitives[2].Vertices[0].Normal);
        Assert.Equal(source.Nodes[0].Transform, preview.Nodes[0].LocalTransform);
        Assert.Equal(source.Nodes[1].Transform, preview.Nodes[1].LocalTransform);
        Assert.Equal(1, Assert.Single(preview.Nodes[0].Children));
        Assert.Equal(0, Assert.Single(Assert.Single(preview.Scenes).RootNodeIndices));
        var nativeWorld = preview.Nodes[1].LocalTransform * preview.Nodes[0].LocalTransform;
        var genericWorld = Assert.Single(generic.LogicalNodes, static node => node.Mesh is not null).WorldMatrix;
        foreach (var position in Triangle(Vector3.UnitZ).Select(static vertex => vertex.Position))
        {
            Assert.InRange(Vector3.Distance(Vector3.Transform(position, genericWorld),
                Vector3.Transform(position, nativeWorld)), 0, 0.00001f);
        }
        AssertMaterialParity(glb, preview);
        Assert.Equal(Shared.SceneLightingModel.MetallicRoughness, preview.Materials[1].LightingModel);
        Assert.Equal(originalVertices, source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Vertices));
        Assert.Equal(originalIndices, source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Indices));
        Assert.Equal(actualNormals, CornerNormals(Adapt(source, "C:/synthetic/placed/static.DFF")));
    }

    /// <summary>Retains untextured portable alpha, exact source identity and inactive raw GS fields without mutating the source.</summary>
    [Theory]
    [InlineData(ModelAlphaMode.Opaque, 0)]
    [InlineData(ModelAlphaMode.Mask, 128)]
    [InlineData(ModelAlphaMode.Blend, 255)]
    public void UntexturedSurfaceAndRawMetadataRemainIndependent(ModelAlphaMode alphaMode, byte fix)
    {
        var source = Document();
        var material = source.Materials[0];
        material.AlphaMode = alphaMode;
        material.AlphaCutoff = 0.375f;
        material.BaseColor = new Vector4(0.25f, 0.5f, 0.75f, 0.625f);
        material.DoubleSided = false;
        material.Unlit = false;
        var metadata = new RwGsAlphaRenderMetadata(0, fix, false, false, false, null);
        material.NativeMetadata.Add(metadata);
        var vertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        const string firstIdentity = "C:/synthetic/first/same-name.DFF";
        const string secondIdentity = "C:/synthetic/second/same-name.DFF";

        var first = Adapt(source, firstIdentity);
        var second = Adapt(source, secondIdentity);
        Assert.Equal(firstIdentity, first.SourceIdentity);
        Assert.Equal(secondIdentity, second.SourceIdentity);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal("DFF", first.SourceFormat);
        Assert.Null(first.SourceProvenance);
        var output = Assert.Single(first.Materials);
        Assert.Equal(material.BaseColor, output.BaseColor);
        Assert.Equal(alphaMode.ToString(), output.AlphaMode.ToString());
        Assert.Equal(material.AlphaCutoff, output.AlphaCutoff);
        Assert.False(output.DoubleSided);
        Assert.False(output.Unlit);
        Assert.Equal(Shared.SceneLightingModel.MetallicRoughness, output.LightingModel);
        Assert.Equal(0f, output.MetallicFactor);
        Assert.Equal(1f, output.RoughnessFactor);
        Assert.Null(output.Texture);
        Assert.Empty(first.Samplers);
        Assert.Empty(first.Images);
        Assert.NotNull(output.ExtrasJson);
        using var extras = JsonDocument.Parse(output.ExtrasJson);
        var extension = extras.RootElement.GetProperty("neversoftRwGsAlpha");
        Assert.Equal(1, extension.GetProperty("version").GetInt32());
        var record = Assert.Single(extension.GetProperty("records").EnumerateArray());
        Assert.Equal(metadata.Kind, record.GetProperty("kind").GetString());
        Assert.Equal(metadata.GsAlpha, record.GetProperty("gsAlpha").GetByte());
        Assert.Equal(metadata.GsAlphaFix, record.GetProperty("gsAlphaFix").GetByte());
        Assert.False(record.GetProperty("isAdditive").GetBoolean());
        Assert.False(record.GetProperty("isSubtractive").GetBoolean());
        Assert.False(record.GetProperty("isBlend").GetBoolean());
        Assert.Equal(metadata.TextureName, record.GetProperty("textureName").GetString());
        Assert.Equal(vertices, source.Meshes[0].Primitives[0].Vertices);
        Assert.Empty(source.Textures);
        Assert.Same(metadata, Assert.Single(material.NativeMetadata));
        Assert.Null(material.TextureIndex);

        // Deliberate later source mutation must not alter either already admitted snapshot.
        source.Meshes[0].Primitives[0].Vertices[0] = vertices[0] with { Normal = Vector3.UnitX };
        material.BaseColor = Vector4.Zero;
        material.NativeMetadata.Clear();
        Assert.Equal(Vector3.UnitZ, first.Meshes[0].Primitives[0].Vertices[0].Normal);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 0.625f), output.BaseColor);
        Assert.Equal(output.ExtrasJson, second.Materials[0].ExtrasJson);
    }

    /// <summary>A manually prepared PNG and resolved binding cannot supply missing source sampler evidence.</summary>
    [Fact]
    public void PreparedTextureWithoutSourceSamplerContractRejects()
    {
        var source = Document();
        var png = Png();
        var originalPng = png.ToArray();
        source.Textures.Add(new ModelTexture
        {
            Name = "prepared-image", PngBytes = png,
            WrapU = ModelTextureWrap.ClampToEdge, WrapV = ModelTextureWrap.MirroredRepeat, NearestFilter = true
        });
        source.Materials[0].TextureIndex = 0;
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "C:/synthetic/prepared.DFF",
            out var preview, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(preview);
        Assert.Equal("DFF texture sampling requires source-complete preparation before native preview.", reason);
        Assert.Equal(originalPng, png);
        Assert.Equal(0, source.Materials[0].TextureIndex);
    }

    /// <summary>Every active family and even identity-looking nonzero GS bytes retain compatibility rendering.</summary>
    [Theory]
    [InlineData(0x0A, false, false, false)]
    [InlineData(0x44, false, false, true)]
    [InlineData(0x48, true, false, false)]
    [InlineData(0x68, true, false, false)]
    [InlineData(0x42, false, true, false)]
    [InlineData(0x62, false, true, false)]
    [InlineData(0xFF, false, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(0, false, true, false)]
    [InlineData(0, false, false, true)]
    public void ActiveOrContradictoryGsMetadataRejects(byte gs, bool additive, bool subtractive, bool blend)
    {
        var source = Document();
        source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(gs, 128, additive, subtractive, blend, null));
        AssertRejected(source);
    }

    /// <summary>Neither duplicate declarations nor an unrelated material extension may be silently dropped.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateOrUnknownMaterialMetadataRejects(bool unknown)
    {
        var source = Document();
        if (unknown)
        {
            source.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 0, string.Empty, 255, 255, 255, 255));
        }
        else
        {
            source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(0, 0, false, false, false, null));
            source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(0, 0, false, false, false, null));
        }
        AssertRejected(source);
    }

    /// <summary>A named texture requires an in-range binding to an actually prepared PNG.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    public void UnresolvedNamedTextureRejects(int? binding, bool unresolvedImage)
    {
        var source = Document();
        source.Materials[0].TextureIndex = binding;
        source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(0, 0, false, false, false, "missing-txd"));
        if (unresolvedImage)
        {
            source.Textures.Add(new ModelTexture { Name = "missing-txd" });
        }
        AssertRejected(source);
    }

    /// <summary>Common deformation, native attributes and scoped extensions remain outside the static profile.</summary>
    [Theory]
    [InlineData("skeleton")]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("morph")]
    [InlineData("packet-color")]
    [InlineData("primitive-flags")]
    [InlineData("wibble")]
    [InlineData("pulse")]
    [InlineData("document-metadata")]
    [InlineData("node-metadata")]
    [InlineData("mesh-metadata")]
    [InlineData("primitive-metadata")]
    public void UnsupportedDomainsRejectWithoutChangingGeometry(string domain)
    {
        var source = Document();
        var primitive = source.Meshes[0].Primitives[0];
        var metadata = new RwGsAlphaRenderMetadata(0, 0, false, false, false, null);
        switch (domain)
        {
            case "skeleton":
                source.Skeletons.Add(new ModelSkeleton { Name = "rig" });
                break;
            case "animation":
                source.Animations.Add(new ModelAnimation { Name = "clip" });
                break;
            case "skin":
            case "morph":
                source.Meshes[0].Primitives[0] = new ModelPrimitive
                {
                    Name = primitive.Name, MaterialIndex = primitive.MaterialIndex,
                    Vertices = primitive.Vertices, Indices = primitive.Indices,
                    Skin = domain == "skin" ? new ModelSkinBinding
                    {
                        SkeletonIndex = 0, Influences = [ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)]
                    } : null,
                    MorphTargets = domain == "morph"
                        ? [new ModelMorphTarget { Name = "pose", PositionDeltas = [Vector3.UnitX, Vector3.Zero, Vector3.Zero] }]
                        : null
                };
                break;
            case "packet-color":
                primitive.Vertices[0] = primitive.Vertices[0] with { PsxPacketColor = Vector4.One };
                break;
            case "primitive-flags":
                primitive.Vertices[0] = primitive.Vertices[0] with { PsxPrimitiveFlags = Vector3.UnitX };
                break;
            case "wibble":
                primitive.Vertices[0] = primitive.Vertices[0] with { TextureWibble = new ModelTextureWibble(1, 0, 1, 0, 0, 0, 0, 1, 1) };
                break;
            case "pulse":
                primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = 1 };
                break;
            case "document-metadata":
                source.NativeMetadata.Add(metadata);
                break;
            case "node-metadata":
                source.Nodes[0].NativeMetadata.Add(metadata);
                break;
            case "mesh-metadata":
                source.Meshes[0].NativeMetadata.Add(metadata);
                break;
            case "primitive-metadata":
                primitive.NativeMetadata.Add(metadata);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(domain));
        }
        var originalVertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        AssertRejected(source);
        Assert.Equal(originalVertices, source.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Other source families cannot enter through a structurally similar static DFF document.</summary>
    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.Ddm)]
    [InlineData(ModelSourceKind.RenderWareBsp)]
    public void SourceKindMustBeDff(ModelSourceKind kind) => AssertRejected(Document(sourceKind: kind));

    /// <summary>Raw morph declarations remain decisive even after normalization has retained only one static triangle.</summary>
    [Theory]
    [InlineData(1, true, true, true)]
    [InlineData(1, true, false, true)]
    [InlineData(2, true, true, false)]
    [InlineData(1, false, true, false)]
    [InlineData(1, false, false, false)]
    public void ParsedMorphEvidenceControlsAdmission(int targets, bool firstVertices, bool firstNormals, bool admitted)
    {
        var clump = RwDffFile.Parse(Dff(targets, firstVertices, firstNormals));
        var geometry = Assert.Single(clump.Geometries);
        Assert.Equal(targets, geometry.SourceMorphTargetCount);
        Assert.Equal(firstVertices ? 3 : 0, geometry.Vertices.Length);
        Assert.Equal(firstNormals, geometry.Normals is { Length: 3 });
        // Keep normalized geometry valid: admission must consult the original parser evidence.
        var source = Document(clump: clump);
        if (admitted)
        {
            Assert.Null(clump.NativePreviewUnsupportedReason);
            Assert.Single(Adapt(source, "C:/synthetic/parsed.DFF").Meshes);
        }
        else
        {
            AssertRejected(source);
        }
    }

    /// <summary>Unobserved source eligibility cannot masquerade as static normalized geometry.</summary>
    [Fact]
    public void MissingSourceEvidenceRejects() => AssertRejected(Document(includeNativeSource: false));

    /// <summary>Frame metadata and matching BinMesh topology are admitted; ignored native effects retain compatibility rendering.</summary>
    [Theory]
    [InlineData("benign", true)]
    [InlineData("binmesh-list", true)]
    [InlineData("binmesh-strip", true)]
    [InlineData("geometry-effect", false)]
    [InlineData("material-effect", false)]
    [InlineData("atomic-effect", false)]
    public void ParsedExtensionsControlAdmission(string extensionCase, bool admitted)
    {
        var parsed = RwDffFile.Parse(Dff(extensionCase: extensionCase));
        // BinMesh correspondence requires the actual source corners; Document authors unrelated nonzero UVs.
        var source = PrepareDffDocument(parsed, null);
        if (admitted)
        {
            Assert.Null(parsed.NativePreviewUnsupportedReason);
            Assert.Single(Adapt(source, "C:/synthetic/metadata.DFF").Meshes);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(parsed.NativePreviewUnsupportedReason));
            AssertRejected(source);
        }
    }

    /// <summary>Compatibility retains complete parsed records while native admission rejects inconsistent source declarations.</summary>
    [Theory]
    [InlineData("frame", "frame data consumption")]
    [InlineData("geometry", "geometry data consumption")]
    [InlineData("geometry-short", "geometry data consumption")]
    [InlineData("atomics", "declared atomic count")]
    [InlineData("geometry-list", "geometry-list struct extent")]
    [InlineData("atomic-header", "atomic struct extent")]
    [InlineData("material-header", "material struct extent")]
    [InlineData("material-list-header", "material-list struct extent")]
    public void DeclarationMismatchRetainsParsedDataButRejectsNativePreview(string mismatch, string reasonFragment)
    {
        var baseline = RwDffFile.Parse(Dff(declarationMismatch:
            mismatch == "geometry-short" ? "geometry-short-baseline" : null));
        var parsed = RwDffFile.Parse(Dff(declarationMismatch: mismatch));
        Assert.Null(baseline.NativePreviewUnsupportedReason);
        var expectedGeometry = Assert.Single(baseline.Geometries);
        var geometry = Assert.Single(parsed.Geometries);
        Assert.Equal(1, geometry.SourceMorphTargetCount);
        Assert.Equal(expectedGeometry.Vertices, geometry.Vertices);
        Assert.Equal(expectedGeometry.Normals, geometry.Normals);
        Assert.Equal(expectedGeometry.Triangles, geometry.Triangles);
        Assert.Equal(expectedGeometry.BoundingSphere, geometry.BoundingSphere);
        var expectedMaterial = Assert.Single(expectedGeometry.Materials);
        var material = Assert.Single(geometry.Materials);
        Assert.Equal((expectedMaterial.R, expectedMaterial.G, expectedMaterial.B, expectedMaterial.A),
            (material.R, material.G, material.B, material.A));
        var expectedFrame = Assert.Single(baseline.Frames);
        var frame = Assert.Single(parsed.Frames);
        Assert.Equal(expectedFrame.LocalTransform, frame.LocalTransform);
        Assert.Equal(expectedFrame.ParentIndex, frame.ParentIndex);
        Assert.Equal(expectedFrame.Flags, frame.Flags);
        var expectedAtomic = Assert.Single(baseline.Atomics);
        var atomic = Assert.Single(parsed.Atomics);
        Assert.Equal(expectedAtomic.FrameIndex, atomic.FrameIndex);
        Assert.Equal(expectedAtomic.GeometryIndex, atomic.GeometryIndex);
        Assert.Equal(expectedAtomic.Flags, atomic.Flags);
        Assert.Null(atomic.SkinData);
        Assert.Contains(reasonFragment, parsed.NativePreviewUnsupportedReason, StringComparison.Ordinal);
        AssertRejected(Document(clump: parsed));
    }

    /// <summary>Duplicate complete material lists preserve compatibility's last-list result but cannot enter native preview.</summary>
    [Fact]
    public void DuplicateMaterialListsRetainLastParsedMaterialButRejectNativePreview()
    {
        var baseline = RwDffFile.Parse(Dff());
        var parsed = RwDffFile.Parse(Dff(declarationMismatch: "duplicate-material-list"));
        Assert.Null(baseline.NativePreviewUnsupportedReason);
        var expectedGeometry = Assert.Single(baseline.Geometries);
        var original = Assert.Single(expectedGeometry.Materials);
        Assert.Equal((byte)255, original.R);
        var geometry = Assert.Single(parsed.Geometries);
        var last = Assert.Single(geometry.Materials);
        Assert.Equal((byte)0x44, last.R);
        Assert.Equal((byte)0x33, last.G);
        Assert.Equal((byte)0x22, last.B);
        Assert.Equal((byte)0x11, last.A);
        Assert.Equal(expectedGeometry.Vertices, geometry.Vertices);
        Assert.Equal(expectedGeometry.Triangles, geometry.Triangles);
        Assert.Contains("Multiple DFF material lists", parsed.NativePreviewUnsupportedReason, StringComparison.Ordinal);
        AssertRejected(Document(clump: parsed));
    }

    /// <summary>A material reference table cannot be ignored merely because two full material records also follow it.</summary>
    [Fact]
    public void MaterialReferencesPreserveBothParsedRecordsButRejectNativePreview()
    {
        var parsed = RwDffFile.Parse(Dff(declarationMismatch: "material-reference"));
        var materials = Assert.Single(parsed.Geometries).Materials;
        Assert.Equal(2, materials.Length);
        Assert.Equal((byte)255, materials[0].R);
        Assert.Equal((byte)0x44, materials[1].R);
        Assert.Equal((byte)0x33, materials[1].G);
        Assert.Equal((byte)0x22, materials[1].B);
        Assert.Equal((byte)0x11, materials[1].A);
        Assert.Equal("DFF material reference-table declarations retain the compatibility viewer.", parsed.NativePreviewUnsupportedReason);
        AssertRejected(Document(clump: parsed));
    }

    /// <summary>Raw material fields remain intact; a valid sampler alone cannot resolve the missing companion image.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(0x00003301u)]
    public void TextureSamplerDeclarationsWithoutCompanionStillRejectNativePreview(uint samplerWord)
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: samplerWord));
        var material = Assert.Single(Assert.Single(parsed.Geometries).Materials);
        Assert.Equal("retained-texture", material.TextureName);
        Assert.Null(material.MaskName);
        Assert.Equal((byte)255, material.R);
        Assert.Equal((byte)255, material.G);
        Assert.Equal((byte)255, material.B);
        Assert.Equal((byte)255, material.A);
        if (samplerWord == 0)
        {
            Assert.False(string.IsNullOrWhiteSpace(parsed.NativePreviewUnsupportedReason));
        }
        else
        {
            Assert.Null(parsed.NativePreviewUnsupportedReason);
            Assert.Equal(samplerWord, Assert.IsType<RwTextureSampler>(material.TextureSampler).RawWord);
        }
        AssertRejected(PrepareDffDocument(parsed, null));
    }

    /// <summary>Real DFF parsing and the production geometry writer retain explicit sampling, original channels and owned PNG bytes.</summary>
    [Theory]
    [InlineData(0x00010301u, Shared.SceneTextureFilter.Nearest, Shared.SceneTextureWrap.ClampToEdge, Shared.SceneTextureWrap.ClampToEdge)]
    [InlineData(0x00001202u, Shared.SceneTextureFilter.Linear, Shared.SceneTextureWrap.MirroredRepeat, Shared.SceneTextureWrap.Repeat)]
    public void ParsedTexturedPreparationRetainsExplicitSamplerAndChannels(uint samplerWord,
        Shared.SceneTextureFilter filter, Shared.SceneTextureWrap wrapU, Shared.SceneTextureWrap wrapV)
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: samplerWord, textureCoordinates: true));
        Assert.Null(parsed.NativePreviewUnsupportedReason);
        var png = Png();
        var originalPng = png.ToArray();
        var requests = new List<string>();
        var source = PrepareDffDocument(parsed, name =>
        {
            requests.Add(name);
            return png;
        });
        Assert.Equal("retained-texture", Assert.Single(requests));
        var vertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        var originalMaterial = Assert.Single(source.Materials);
        var originalGeneric = GenericGlb(source);
        const string identity = "archive-source::occurrence-7::models/static.dff";
        var scene = Adapt(source, identity);
        Assert.Equal(identity, scene.SourceIdentity);
        Assert.Single(requests); // Native copying must not perform another source/companion lookup.
        Assert.Equal(originalPng, Assert.Single(scene.Images).CopyContent());
        Assert.Equal(new Shared.SceneSampler(wrapU, wrapV, filter, filter), Assert.Single(scene.Samplers));
        var material = Assert.Single(scene.Materials);
        Assert.Equal(new Shared.SceneTextureBinding(0, 0), material.Texture);
        Assert.Equal(originalMaterial.BaseColor, material.BaseColor);
        Assert.Equal(Shared.SceneAlphaMode.Blend, material.AlphaMode); // The original PNG contains partial alpha.
        Assert.True(material.Unlit);
        Assert.True(material.DoubleSided);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(ExpectedTexturedUvs, primitive.Vertices.Select(static vertex => vertex.TexCoord));
        Assert.Equal(ExpectedTexturedColors, primitive.Vertices.Select(static vertex => vertex.Color));
        using var extras = JsonDocument.Parse(Assert.IsType<string>(material.ExtrasJson));
        var sampler = extras.RootElement.GetProperty("neversoftRwTextureSampler");
        Assert.Equal("dffDeclaration", sampler.GetProperty("policy").GetString());
        Assert.Equal(samplerWord, sampler.GetProperty("rawWord").GetUInt32());
        Assert.False(sampler.GetProperty("requestsGeneratedMipmaps").GetBoolean());
        Assert.Equal("retained-texture", sampler.GetProperty("textureName").GetString());
        Assert.Equal(originalGeneric, GenericGlb(source));
        Assert.Equal(vertices, source.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(originalPng, png);
        png[0] ^= 0xFF;
        Assert.Equal(originalPng, Assert.Single(scene.Images).CopyContent());
    }

    /// <summary>One PNG can serve two original material occurrences without collapsing their different sampler declarations.</summary>
    [Fact]
    public void SharedImageRetainsIndependentMaterialSamplers()
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: 0x00001101u,
            textureCoordinates: true, secondTextureSamplerWord: 0x00003202u));
        Assert.Null(parsed.NativePreviewUnsupportedReason);
        var png = Png();
        var reads = 0;
        var source = PrepareDffDocument(parsed, name =>
        {
            Assert.Equal("retained-texture", name);
            reads++;
            return png;
        });
        Assert.Equal(2, reads);
        Assert.Single(source.Textures);
        var scene = Adapt(source, "archive-source::occurrence-8::models/static.dff");
        Assert.Equal(2, reads);
        Assert.Single(scene.Images);
        Assert.Equal(2, scene.Samplers.Count);
        Assert.Equal(new Shared.SceneTextureBinding(0, 0), scene.Materials[0].Texture);
        Assert.Equal(new Shared.SceneTextureBinding(0, 1), scene.Materials[1].Texture);
        Assert.Equal(new Shared.SceneSampler(Shared.SceneTextureWrap.Repeat, Shared.SceneTextureWrap.Repeat,
            Shared.SceneTextureFilter.Nearest, Shared.SceneTextureFilter.Nearest), scene.Samplers[0]);
        Assert.Equal(new Shared.SceneSampler(Shared.SceneTextureWrap.MirroredRepeat, Shared.SceneTextureWrap.ClampToEdge,
            Shared.SceneTextureFilter.Linear, Shared.SceneTextureFilter.Linear), scene.Samplers[1]);
        Assert.Equal(new Vector4(0x44 / 255f, 0x33 / 255f, 0x22 / 255f, 0x11 / 255f), scene.Materials[1].BaseColor);
        Assert.Equal(2, Assert.Single(scene.Meshes).Primitives.Count);
    }

    /// <summary>Prepared values cannot be rebound to a different original material or image merely because a PNG exists.</summary>
    [Theory]
    [InlineData("color")]
    [InlineData("texture-name")]
    [InlineData("gs-record")]
    [InlineData("missing-binding")]
    [InlineData("omitted-texture-presentation")]
    public void TexturedPreparationMismatchRetainsCompatibility(string mismatch)
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: 0x00001101u, textureCoordinates: true));
        var png = Png();
        var source = PrepareDffDocument(parsed, _ => png);
        switch (mismatch)
        {
            case "color":
                source.Materials[0].BaseColor = Vector4.Zero;
                break;
            case "texture-name":
                source.Textures[0] = new ModelTexture { Name = "other-occurrence", PngBytes = png };
                break;
            case "gs-record":
                source.Materials[0].NativeMetadata.Clear();
                source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(0, 1, false, false, false, "retained-texture"));
                break;
            case "missing-binding":
                source.Materials[0].TextureIndex = null;
                break;
            case "omitted-texture-presentation":
                source.Textures.Clear();
                source.Materials[0].TextureIndex = null;
                source.Materials[0].NativeMetadata.Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mismatch));
        }
        AssertRejected(source);
    }

    /// <summary>The compatibility writer's zero-UV substitute cannot certify original textured coordinate data.</summary>
    [Fact]
    public void MissingOriginalUvsRetainsCompatibility()
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: 0x00001101u));
        Assert.Null(parsed.NativePreviewUnsupportedReason);
        Assert.Null(Assert.Single(parsed.Geometries).UVs);
        var png = Png();
        var source = PrepareDffDocument(parsed, _ => png);
        Assert.All(source.Meshes[0].Primitives[0].Vertices, static vertex => Assert.Equal(Vector2.Zero, vertex.TexCoord));
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "C:/synthetic/no-uv.dff",
            out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Equal("Textured DFF requires complete original texture coordinates.", reason);
    }

    /// <summary>Both authored and generated mip requests remain unsupported even when a valid level-zero PNG is available.</summary>
    [Theory]
    [InlineData(0x00003303u)]
    [InlineData(0x00013304u)]
    [InlineData(0x00003305u)]
    [InlineData(0x00013306u)]
    public void MipFilteringDoesNotInventImageLevels(uint samplerWord)
    {
        var parsed = RwDffFile.Parse(Dff(textureSamplerWord: samplerWord, textureCoordinates: true));
        Assert.Null(parsed.NativePreviewUnsupportedReason);
        var png = Png();
        var source = PrepareDffDocument(parsed, _ => png);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "C:/synthetic/mips.dff",
            out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Equal("DFF mip filtering requires source-complete authored or generated mip preparation.", reason);
        Assert.Equal(png, Assert.Single(source.Textures).PngBytes);
    }

    /// <summary>Cancellation wins before preparation even when authored normals would skip smoothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledPreparationLeavesSourceUntouched(bool preserveNormals)
    {
        var source = Document(preserveNormals);
        var original = source.Meshes[0].Primitives[0].Vertices.ToArray();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() => DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(
            source, "C:/synthetic/static.DFF", out _, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(original, source.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Obtains a complete snapshot with the supplied source identity or exposes its rejection reason.</summary>
    private static Shared.ModelDocument Adapt(ModelDocument source, string identity)
    {
        Assert.True(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, identity,
            out var preview, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Null(reason);
        return preview;
    }

    /// <summary>Requires a reason and no partial scene when a source needs compatibility rendering.</summary>
    private static void AssertRejected(ModelDocument source)
    {
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "C:/synthetic/static.DFF",
            out var preview, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(preview);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Forces the established generic writer so the adapter cannot serve as its own parity oracle.</summary>
    private static byte[] GenericGlb(ModelDocument source)
    {
        var generic = new ModelDocument
        {
            Name = source.Name, SourceKind = ModelSourceKind.Generic, PreserveVertexNormals = source.PreserveVertexNormals
        };
        generic.Scenes.AddRange(source.Scenes);
        generic.Nodes.AddRange(source.Nodes);
        generic.Meshes.AddRange(source.Meshes);
        generic.Materials.AddRange(source.Materials);
        generic.Textures.AddRange(source.Textures);
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(generic);
        Assert.NotNull(bytes);
        Assert.Equal(source.Meshes.Sum(static mesh => mesh.Primitives.Sum(static primitive => primitive.TriangleCount)), triangles);
        return bytes;
    }

    /// <summary>Reads serialized generic material fields independently of the Shared material copier.</summary>
    private static void AssertMaterialParity(byte[] glb, Shared.ModelDocument preview)
    {
        var jsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12, 4));
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        var materials = json.RootElement.GetProperty("materials");
        Assert.Equal(preview.Materials.Count, materials.GetArrayLength());
        foreach (var material in preview.Materials)
        {
            var expected = materials.EnumerateArray().Single(candidate => candidate.GetProperty("name").GetString() == material.Name);
            var pbr = expected.GetProperty("pbrMetallicRoughness");
            var factor = pbr.GetProperty("baseColorFactor");
            Assert.Equal(new Vector4(factor[0].GetSingle(), factor[1].GetSingle(), factor[2].GetSingle(), factor[3].GetSingle()), material.BaseColor);
            var alpha = expected.TryGetProperty("alphaMode", out var mode) ? mode.GetString() : "OPAQUE";
            Assert.Equal(alpha, material.AlphaMode.ToString().ToUpperInvariant());
            if (material.AlphaMode == Shared.SceneAlphaMode.Mask)
            {
                Assert.Equal(expected.GetProperty("alphaCutoff").GetSingle(), material.AlphaCutoff);
            }
            Assert.Equal(expected.TryGetProperty("doubleSided", out var sided) && sided.GetBoolean(), material.DoubleSided);
            Assert.Equal(expected.TryGetProperty("extensions", out var extensions) &&
                extensions.TryGetProperty("KHR_materials_unlit", out _), material.Unlit);
            if (!material.Unlit)
            {
                Assert.Equal(pbr.GetProperty("metallicFactor").GetSingle(), material.MetallicFactor);
                Assert.Equal(pbr.TryGetProperty("roughnessFactor", out var roughness) ? roughness.GetSingle() : 1f, material.RoughnessFactor);
            }
        }
    }

    /// <summary>Expands immutable preview normals in original primitive and triangle-corner order.</summary>
    private static Vector3[] CornerNormals(Shared.ModelDocument preview) => preview.Meshes
        .SelectMany(static mesh => mesh.Primitives)
        .SelectMany(static primitive => primitive.Indices.Select(index => primitive.Vertices[index].Normal)).ToArray();

    /// <summary>Uses the production DFF normalization step with one caller-supplied exact companion resolver.</summary>
    /// <param name="clump">The real parsed DFF, including its original sampler and geometry declarations.</param>
    /// <param name="textureProvider">The already resolved companion PNG provider, or null for a missing companion.</param>
    /// <returns>The same native-source and geometry/material preparation shape used by MeshModelParser.</returns>
    private static ModelDocument PrepareDffDocument(RwDffClump clump, MeshNamedTextureResolver? textureProvider)
    {
        var document = ModelDocument.CreateNative("same-name", ModelSourceKind.RenderWareDff,
            new RenderWareDffNativeSource(clump, textureProvider));
        RwGeometryWriter.PopulateRwDff(document, clump, textureProvider);
        return document;
    }

    /// <summary>Creates a complete untextured triangle without extensions unless a test authors one.</summary>
    private static ModelDocument Document(bool preserveNormals = false, ModelSourceKind sourceKind = ModelSourceKind.RenderWareDff,
        RwDffClump? clump = null, bool includeNativeSource = true)
    {
        var document = new ModelDocument
        {
            Name = "same-name", SourceKind = sourceKind, PreserveVertexNormals = preserveNormals,
            NativeSource = includeNativeSource ? new RenderWareDffNativeSource(clump ?? RwDffFile.Parse(Dff()), null) : null
        };
        document.Materials.Add(new RenderMaterial { Name = "surface" });
        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ)));
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 0 });
        return document;
    }

    /// <summary>Authors three distinct corners with one unit normal and portable vertex channels.</summary>
    private static ModelVertex[] Triangle(Vector3 normal) =>
    [
        new(Vector3.Zero, normal, Vector4.One, Vector2.Zero),
        new(Vector3.UnitX, normal, Vector4.One, Vector2.UnitX),
        new(Vector3.UnitY, normal, Vector4.One, Vector2.UnitY)
    ];

    /// <summary>Creates one source triangle retaining its exact material and vertex order.</summary>
    private static ModelPrimitive Primitive(int materialIndex, ModelVertex[] vertices) => new()
    {
        Name = "triangles", MaterialIndex = materialIndex, Vertices = vertices, Indices = [0, 1, 2]
    };

    /// <summary>Encodes a tiny prepared TXD-like PNG with opaque, partial and transparent alpha samples.</summary>
    private static byte[] Png()
    {
        using var image = new Image<Rgba32>(3, 1);
        image[0, 0] = new Rgba32(20, 40, 60, 255);
        image[1, 0] = new Rgba32(100, 120, 140, 128);
        image[2, 0] = new Rgba32(180, 200, 220, 0);
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        return encoded.ToArray();
    }

    /// <summary>Writes a small DFF envelope with optional inconsistent declarations while retaining complete parsed records.</summary>
    private static byte[] Dff(int targets = 1, bool firstVertices = true, bool firstNormals = true,
        string? extensionCase = null, string? declarationMismatch = null, uint? textureSamplerWord = null,
        bool textureCoordinates = false, uint? secondTextureSamplerWord = null) =>
        Chunk(RwChunkReader.RW_CLUMP, clump =>
        {
            clump.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
            {
                writer.Write(declarationMismatch == "atomics" ? 2 : 1); // one actual atomic below
                writer.Write(0); // lights
                writer.Write(0); // cameras
            }));
            clump.Write(Chunk(RwChunkReader.RW_FRAME_LIST, frames =>
            {
                frames.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(1);
                    for (var index = 0; index < 12; index++)
                    {
                        writer.Write(index is 0 or 4 or 8 ? 1f : 0f);
                    }
                    writer.Write(-1);
                    writer.Write(0);
                    if (declarationMismatch == "frame")
                    {
                        writer.Write(0); // declared struct includes an extra unconsumed word
                    }
                }));
                frames.Write(DffExtension(RwChunkReader.RW_FRAME_LIST, extensionCase));
            }));
            clump.Write(Chunk(RwChunkReader.RW_GEOMETRY_LIST, geometries =>
            {
                geometries.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(1);
                    if (declarationMismatch == "geometry-list")
                    {
                        writer.Write(0);
                    }
                }));
                geometries.Write(Chunk(RwChunkReader.RW_GEOMETRY, geometry =>
                {
                    geometry.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                    {
                        writer.Write((ushort)(textureCoordinates ? 0x000C : 0)); // textured and prelit when requested
                        writer.Write((ushort)(textureCoordinates ? 1 : 0)); // UV set count
                        var triangleCount = secondTextureSamplerWord.HasValue ? 2 : 1;
                        writer.Write(triangleCount);
                        writer.Write(3); // vertex count
                        writer.Write(targets);
                        if (textureCoordinates)
                        {
                            writer.Write(0xFF804020u);
                            writer.Write(0x80406080u);
                            writer.Write(0x00010203u);
                            writer.Write(-0.25f);
                            writer.Write(1.5f);
                            writer.Write(1.25f);
                            writer.Write(-0.5f);
                            writer.Write(0.5f);
                            writer.Write(0.75f);
                        }
                        for (var triangle = 0; triangle < triangleCount; triangle++)
                        {
                            writer.Write((ushort)1); // v2
                            writer.Write((ushort)0); // v1
                            writer.Write((ushort)triangle); // independent material occurrence
                            writer.Write((ushort)2); // v3
                        }
                        for (var target = 0; target < targets; target++)
                        {
                            var hasVertices = target != 0 || firstVertices;
                            var hasNormals = target != 0 || firstNormals;
                            WriteVector(writer, Vector3.Zero);
                            writer.Write(2f); // bounding sphere radius
                            writer.Write(hasVertices ? 1 : 0);
                            writer.Write(hasNormals ? 1 : 0);
                            if (hasVertices)
                            {
                                foreach (var vertex in Triangle(Vector3.UnitZ))
                                {
                                    WriteVector(writer, vertex.Position + target * Vector3.UnitZ);
                                }
                            }
                            if (hasNormals)
                            {
                                for (var index = 0; index < 3; index++)
                                {
                                    if (index == 2 && (declarationMismatch is "geometry-short" or "geometry-short-baseline"))
                                    {
                                        // Identical final normal bits also form a complete empty extension header.
                                        writer.Write(RwChunkReader.RW_EXTENSION);
                                        writer.Write(0u);
                                        writer.Write(0u);
                                    }
                                    else
                                    {
                                        WriteVector(writer, Vector3.UnitZ);
                                    }
                                }
                            }
                        }
                        if (declarationMismatch == "geometry")
                        {
                            writer.Write(0); // following children remain aligned after this unconsumed word
                        }
                    }, declarationMismatch == "geometry-short" ? -12 : 0));
                    geometry.Write(DffMaterialList(uint.MaxValue, extensionCase, textureSamplerWord, declarationMismatch, secondTextureSamplerWord));
                    if (declarationMismatch == "duplicate-material-list")
                    {
                        geometry.Write(DffMaterialList(0x11223344u, extensionCase, textureSamplerWord, declarationMismatch));
                    }
                    geometry.Write(DffExtension(RwChunkReader.RW_GEOMETRY, extensionCase));
                }));
            }));
            clump.Write(Chunk(RwChunkReader.RW_ATOMIC, atomic =>
            {
                atomic.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(0); // frame index
                    writer.Write(0); // geometry index
                    writer.Write(4); // render flag
                    writer.Write(0);
                    if (declarationMismatch == "atomic-header")
                    {
                        writer.Write(0);
                    }
                }));
                atomic.Write(DffExtension(RwChunkReader.RW_ATOMIC, extensionCase));
            }));
            clump.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
        });

    /// <summary>Encodes original colors, sampler declarations and optional material-list inconsistencies without parser mocks.</summary>
    private static byte[] DffMaterialList(uint rgba, string? extensionCase, uint? textureSamplerWord,
        string? declarationMismatch, uint? secondTextureSamplerWord = null) => Chunk(RwChunkReader.RW_MATERIAL_LIST, materials =>
    {
        var count = declarationMismatch == "material-reference" || secondTextureSamplerWord.HasValue ? 2 : 1;
        materials.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
        {
            writer.Write(count);
            writer.Write(-1);
            if (count == 2)
            {
                writer.Write(declarationMismatch == "material-reference" ? 0 : -1); // reference or independent source occurrence
            }
            if (declarationMismatch == "material-list-header")
            {
                writer.Write(0);
            }
        }));
        for (var index = 0; index < count; index++)
        {
            var color = index == 0 ? rgba : 0x11223344u;
            var declaredSampler = index == 0 ? textureSamplerWord : secondTextureSamplerWord ?? textureSamplerWord;
            materials.Write(Chunk(RwChunkReader.RW_MATERIAL, material =>
            {
                material.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(0);
                    writer.Write(color);
                    writer.Write(0);
                    writer.Write(declaredSampler.HasValue ? 1 : 0);
                    writer.Write(1f);
                    writer.Write(0f);
                    writer.Write(1f);
                    if (declarationMismatch == "material-header")
                    {
                        writer.Write(0);
                    }
                }));
                if (declaredSampler is { } samplerWord)
                {
                    material.Write(Chunk(RwChunkReader.RW_TEXTURE, texture =>
                    {
                        texture.Write(Chunk(RwChunkReader.RW_STRUCT, writer => writer.Write(samplerWord)));
                        texture.Write(Chunk(RwChunkReader.RW_STRING, static writer => writer.Write("retained-texture\0\0\0\0"u8)));
                        texture.Write(Chunk(RwChunkReader.RW_STRING, static writer => writer.Write(0u))); // empty mask name
                        texture.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
                    }));
                }
                material.Write(DffExtension(RwChunkReader.RW_MATERIAL, extensionCase));
            }));
        }
    });

    /// <summary>Authors supported frame/BinMesh metadata or an unsupported effect in its original owner domain.</summary>
    private static byte[] DffExtension(uint owner, string? extensionCase) => Chunk(RwChunkReader.RW_EXTENSION, writer =>
    {
        if (extensionCase == "benign" && owner == RwChunkReader.RW_FRAME_LIST)
        {
            writer.Write(Chunk(0x0253F2FE, static name =>
            {
                name.Write(0x746F6F72u); // root
                name.Write((byte)0);
            }));
            writer.Write(Chunk(0x011E, static hierarchy =>
            {
                hierarchy.Write(0x100);
                hierarchy.Write(0);
                hierarchy.Write(0);
            }));
        }
        if ((extensionCase is "binmesh-list" or "binmesh-strip") && owner == RwChunkReader.RW_GEOMETRY)
        {
            writer.Write(Chunk(0x050E, binmesh =>
            {
                // Both draw declarations are complete and use the original triangle's material and corners.
                // The native admission decoder must verify this match before using the source draw order.
                binmesh.Write(extensionCase == "binmesh-strip" ? 1 : 0);
                binmesh.Write(1); // material groups
                binmesh.Write(3); // total indices
                binmesh.Write(3); // group indices
                binmesh.Write(0); // material
                binmesh.Write(0);
                binmesh.Write(1);
                binmesh.Write(2);
            }));
        }
        var effectOwner = extensionCase switch
        {
            "geometry-effect" => RwChunkReader.RW_GEOMETRY,
            "material-effect" => RwChunkReader.RW_MATERIAL,
            "atomic-effect" => RwChunkReader.RW_ATOMIC,
            _ => 0u
        };
        if (owner == effectOwner)
        {
            writer.Write(Chunk(0x0120, static effect => effect.Write(1))); // MatFX declaration
        }
    });

    /// <summary>Encodes original payload bytes with an optional declared-size mismatch for source admission tests.</summary>
    private static byte[] Chunk(uint type, Action<BinaryWriter> writePayload, int declaredSizeAdjustment = 0)
    {
        using var payload = new MemoryStream();
        using var payloadWriter = new BinaryWriter(payload);
        writePayload(payloadWriter);
        payloadWriter.Flush();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(type);
        writer.Write(checked((uint)(payload.Length + declaredSizeAdjustment)));
        writer.Write(0x34000u);
        writer.Write(payload.ToArray());
        writer.Flush();
        return output.ToArray();
    }

    /// <summary>Writes a source vector in the little-endian float layout consumed by the DFF parser.</summary>
    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
