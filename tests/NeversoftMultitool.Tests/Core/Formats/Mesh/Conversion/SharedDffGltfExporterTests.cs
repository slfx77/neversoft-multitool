// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SharpGLTF.Schema2;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Reads actual saved GLBs from the ordinary DFF adapter and independently forces the compatibility graph.</summary>
public sealed class SharedDffGltfExporterTests : IDisposable
{
    /// <summary>The independently stated child ordering retained by the saved hierarchy.</summary>
    private static readonly int[] ExpectedChildNodeIndices = [1, 2];
    /// <summary>The original first BinMesh batch, before preview material ordering.</summary>
    private static readonly int[] ExpectedFirstBinMeshIndices = [1, 3, 2];
    /// <summary>The original second BinMesh batch, before preview material ordering.</summary>
    private static readonly int[] ExpectedSecondBinMeshIndices = [0, 1, 2];
    private readonly string _root;
    private readonly ITestOutputHelper _testOutput;

    /// <summary>Creates one uniquely owned output root inside the checkout's existing ignored TestOutput directory.</summary>
    /// <param name="paths">The assembly's existing fixture and repository-output resolver.</param>
    /// <param name="testOutput">Receives actual saved-file path, byte length, hash and existing validator results.</param>
    public SharedDffGltfExporterTests(TestPaths paths, ITestOutputHelper testOutput)
    {
        Assert.NotNull(paths.TestOutputDir);
        _root = Path.Combine(paths.TestOutputDir, "shared-dff-glb-" + Guid.NewGuid().ToString("N"));
        _testOutput = testOutput;
        Directory.CreateDirectory(_root);
    }

    /// <summary>Removes only this test instance's uniquely owned synthetic GLB outputs.</summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Preserves prepared hierarchy, duplicate labels, mesh instances, geometry and actual output accounting.</summary>
    /// <param name="preserveNormals">Whether original hard-edge normals must bypass smoothing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedStaticGraphRetainsHierarchyInstancesAndGeometry(bool preserveNormals)
    {
        var source = StaticSource(preserveNormals);
        var originalVertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        var originalIndices = source.Meshes[0].Primitives[0].Indices.ToArray();
        source.Scenes.Clear();
        source.Nodes.Clear();
        var parent = new ModelNode { Name = "duplicate", Transform = Matrix4x4.CreateTranslation(3, -2, 7) };
        parent.ChildNodeIndices.AddRange([1, 2]);
        source.Nodes.Add(parent);
        source.Nodes.Add(new ModelNode { Name = "duplicate", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(1, 2, 3) });
        source.Nodes.Add(new ModelNode { Name = "duplicate", MeshIndex = 0, Transform = Matrix4x4.CreateScale(2, 3, 4) });
        var definition = new ModelScene { Name = "authored scene" };
        definition.RootNodeIndices.Add(0);
        source.Scenes.Add(definition);

        var (model, result, _) = Export(source);
        AssertShared(model);
        Assert.Equal(3, model.LogicalNodes.Count);
        Assert.Equal(source.Nodes.Select(static node => node.Name), model.LogicalNodes.Select(static node => node.Name));
        Assert.Same(Assert.Single(model.LogicalScenes), model.DefaultScene);
        Assert.Equal("authored scene", model.DefaultScene!.Name);
        Assert.Equal(0, Assert.Single(model.DefaultScene.VisualChildren).LogicalIndex);
        Assert.Equal(ExpectedChildNodeIndices, model.LogicalNodes[0].VisualChildren.Select(static node => node.LogicalIndex));
        Assert.Same(Assert.Single(model.LogicalMeshes), model.LogicalNodes[1].Mesh);
        Assert.Same(model.LogicalNodes[1].Mesh, model.LogicalNodes[2].Mesh);
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            Assert.Equal(source.Nodes[index].Transform, model.LogicalNodes[index].LocalMatrix);
        }
        Assert.Equal(source.Nodes[1].Transform * parent.Transform, model.LogicalNodes[1].WorldMatrix);
        Assert.Equal(source.Nodes[2].Transform * parent.Transform, model.LogicalNodes[2].WorldMatrix);
        var primitive = Assert.Single(model.LogicalMeshes[0].Primitives);
        Assert.Equal(originalIndices.Select(static index => (uint)index), primitive.GetIndices());
        Assert.Equal(originalVertices.Select(static vertex => vertex.Position), primitive.GetVertexAccessor("POSITION").AsVector3Array());
        Assert.Equal(originalVertices.Select(static vertex => vertex.TexCoord), primitive.GetVertexAccessor("TEXCOORD_0").AsVector2Array());
        Assert.Equal(2, result.Triangles);
        Assert.Equal(model.LogicalMaterials.Count, result.MaterialCount);
        Assert.Equal(model.LogicalTextures.Count, result.TextureCount);
        Assert.Empty(result.Warnings);
        AssertNormals(source, model);
        Assert.Equal(originalVertices, source.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(originalIndices, source.Meshes[0].Primitives[0].Indices);
    }

    /// <summary>Retains every original skin slot, inverse bind, HAnim identity and separate coordinate root in the saved file.</summary>
    /// <param name="preserveNormals">Whether stored source normals bypass all smoothing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedRestSkinRetainsAllSlotsInverseBindsAndCoordinateRoot(bool preserveNormals)
    {
        var source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build(), preserveNormals);
        var original = source.Meshes[0].Primitives[0];
        var (model, result, _) = Export(source);
        AssertShared(model);
        Assert.Empty(model.LogicalAnimations);
        var skin = Assert.Single(model.LogicalSkins);
        Assert.Same(skin, model.LogicalNodes[0].Skin);
        Assert.Equal(source.Skeletons[0].RootTransform, skin.Skeleton!.LocalMatrix);
        Assert.Equal(source.Skeletons[0].Bones.Count, skin.JointsCount);
        for (var index = 0; index < skin.JointsCount; index++)
        {
            var (node, inverse) = skin.GetJoint(index);
            var bone = source.Skeletons[0].Bones[index];
            Assert.Equal(bone.Name, node.Name);
            Assert.Equal(bone.LocalTransform, node.LocalMatrix);
            Assert.Equal(bone.InverseBindMatrix, inverse);
            Assert.Equal(bone.NativeChecksum, node.Extras!["neversoftNativeBoneId"]!.GetValue<uint>());
        }
        var primitive = Assert.Single(Assert.Single(model.LogicalMeshes).Primitives);
        var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
        var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
        Assert.Equal(original.Vertices.Length, joints.Count);
        Assert.Equal(original.Vertices.Length, weights.Count);
        for (var index = 0; index < original.Vertices.Length; index++)
        {
            var expected = original.Skin!.Influences[index];
            Assert.Equal(new Vector4(expected.Joint0, expected.Joint1, expected.Joint2, expected.Joint3), joints[index]);
            Assert.Equal(new Vector4(expected.Weight0, expected.Weight1, expected.Weight2, expected.Weight3), weights[index]);
        }
        Assert.Equal(original.Indices.Select(static index => (uint)index), primitive.GetIndices());
        Assert.Equal(1, result.Triangles);
        Assert.Empty(result.Warnings);
        AssertNormals(source, model);
    }

    /// <summary>Preserves original per-material sampling when two declarations share the same prepared PNG occurrence.</summary>
    [Fact]
    public void SavedMaterialsKeepIndependentOriginalSamplersAndRawDeclarations()
    {
        var clump = RwDffFile.Parse(DffThumbnailCompanionFixture.BuildDff());
        var geometry = clump.Geometries[0];
        var triangle = geometry.Triangles[0];
        var first = Material(geometry.Materials[0], 0x00003301u);
        var second = Material(geometry.Materials[0], 0x00001202u);
        var changed = Geometry(geometry, triangles:
            [new RwTriangle(triangle.V0, triangle.V1, triangle.V2, 0), new RwTriangle(triangle.V0, triangle.V1, triangle.V2, 1)],
            materials: [first, second]);
        var source = StaticSource(true, Clump(clump, changed));
        var originalPng = Assert.Single(source.Textures).PngBytes!.ToArray();
        var (model, result, bytes) = Export(source);
        AssertShared(model);
        Assert.Equal(originalPng, Assert.Single(model.LogicalImages).Content.Content.ToArray());
        using var json = GlbJson(bytes);
        var root = json.RootElement;
        var materials = root.GetProperty("materials");
        Assert.Equal(2, materials.GetArrayLength());
        AssertSampler(root, materials[0], 9728, 33071, 33071, first.TextureSampler!.RawWord);
        AssertSampler(root, materials[1], 9729, 33648, 10497, second.TextureSampler!.RawWord);
        Assert.Equal(2, result.MaterialCount);
        Assert.Equal(2, result.TextureCount);
        Assert.Empty(result.Warnings);
        Assert.Equal(originalPng, source.Textures[0].PngBytes);
    }

    /// <summary>Retains interpreted alpha/lit state and exact eight-bit source colors in the saved indexed graph.</summary>
    /// <param name="alphaMode">The existing prepared alpha interpretation; no new GS equation is inferred.</param>
    [Theory]
    [InlineData(ModelAlphaMode.Opaque)]
    [InlineData(ModelAlphaMode.Mask)]
    [InlineData(ModelAlphaMode.Blend)]
    public void SavedColorsAndPreparedMaterialStateRemainOriginal(ModelAlphaMode alphaMode)
    {
        var clump = RwDffFile.Parse(DffThumbnailCompanionFixture.BuildDff());
        RwVertexColor[] colors = [new(31, 63, 127, 255), new(191, 95, 47, 128), new(3, 7, 11, 0)];
        var source = StaticSource(true, Clump(clump, Geometry(clump.Geometries[0], colors: colors)));
        var original = source.Materials[0];
        original.AlphaMode = alphaMode;
        original.AlphaCutoff = 0.375f;
        original.Unlit = false;
        original.DoubleSided = false;
        var (model, _, bytes) = Export(source);
        AssertShared(model);
        var primitive = Assert.Single(Assert.Single(model.LogicalMeshes).Primitives);
        var actual = primitive.GetVertexAccessor("COLOR_0").AsVector4Array();
        var expected = source.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Color).ToArray();
        Assert.Equal(expected, actual);
        using var json = GlbJson(bytes);
        var material = json.RootElement.GetProperty("materials")[0];
        Assert.Equal(original.Name, material.GetProperty("name").GetString());
        Assert.Equal(alphaMode.ToString().ToUpperInvariant(),
            material.TryGetProperty("alphaMode", out var mode) ? mode.GetString() : "OPAQUE");
        if (alphaMode == ModelAlphaMode.Mask)
        {
            Assert.Equal(original.AlphaCutoff, material.GetProperty("alphaCutoff").GetSingle());
        }
        Assert.False(material.TryGetProperty("doubleSided", out var sided) && sided.GetBoolean());
        Assert.False(material.TryGetProperty("extensions", out var extensions) && extensions.TryGetProperty("KHR_materials_unlit", out _));
        var pbr = material.GetProperty("pbrMetallicRoughness");
        Assert.Equal(0f, pbr.GetProperty("metallicFactor").GetSingle());
        Assert.Equal(1f, pbr.TryGetProperty("roughnessFactor", out var roughness) ? roughness.GetSingle() : 1f);
    }

    /// <summary>Retains prepared primitive order and exact original BinMesh declarations without adopting preview order.</summary>
    [Fact]
    public void ExportKeepsPreparedOrderAndRetainsOriginalBinMeshData()
    {
        var source = BinMeshSource();
        var token = TestContext.Current.CancellationToken;
        Assert.True(DdmNeutralSceneAdapter.TryAdaptDffForExport(source, out var export, out var reason, token), reason);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "synthetic-binmesh",
            out var preview, out reason, token), reason);
        Assert.Equal(0, export.Meshes[0].Primitives[0].MaterialIndex);
        Assert.Equal(1, preview.Meshes[0].Primitives[0].MaterialIndex);
        Assert.Equal(source.Meshes[0].Primitives[0].Indices, export.Meshes[0].Primitives[0].Indices);
        var (model, result, bytes) = Export(source);
        AssertShared(model);
        Assert.Equal(0, model.LogicalMeshes[0].Primitives[0].Material!.LogicalIndex);
        using var json = GlbJson(bytes);
        var metadata = json.RootElement.GetProperty("extras").GetProperty("neversoftRwDffSource");
        Assert.Equal(1, metadata.GetProperty("version").GetInt32());
        Assert.Equal("prepared-geometry-material-order", metadata.GetProperty("primitiveOrder").GetString());
        var original = Assert.Single(metadata.GetProperty("geometries").EnumerateArray()).GetProperty("binMesh");
        Assert.Equal(0u, original.GetProperty("flags").GetUInt32());
        Assert.Equal(6, original.GetProperty("totalIndexCount").GetInt32());
        var batches = original.GetProperty("meshes");
        Assert.Equal(1, batches[0].GetProperty("materialIndex").GetInt32());
        Assert.Equal(ExpectedFirstBinMeshIndices, batches[0].GetProperty("indices").EnumerateArray().Select(static index => index.GetInt32()));
        Assert.Equal(0, batches[1].GetProperty("materialIndex").GetInt32());
        Assert.Equal(ExpectedSecondBinMeshIndices, batches[1].GetProperty("indices").EnumerateArray().Select(static index => index.GetInt32()));
        Assert.Equal(0, Assert.Single(metadata.GetProperty("atomics").EnumerateArray()).GetProperty("geometryIndex").GetInt32());
        Assert.Equal(2, result.Triangles);
        AssertNormals(source, model);
    }

    /// <summary>Matches legacy welded-vertex normal votes instead of weighting repeated indexed corners more heavily.</summary>
    /// <param name="preserveNormals">Whether source hard edges bypass averaging.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedNormalsMatchCompatibilityFullVertexWelding(bool preserveNormals)
    {
        var clump = RwDffFile.Parse(DffThumbnailCompanionFixture.BuildDff());
        var geometry = clump.Geometries[0];
        Vector3[] positions = [.. geometry.Vertices, .. geometry.Vertices, .. geometry.Vertices];
        Vector3[] normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ,
            Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY];
        Vector2[] uvs = [.. geometry.UVs!, .. geometry.UVs, .. geometry.UVs];
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(3, 4, 5, 0), new(6, 7, 8, 0)];
        var source = StaticSource(preserveNormals, Clump(clump,
            Geometry(geometry, positions: positions, normals: normals, uvs: uvs, triangles: triangles)));
        var originalNormals = source.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Normal).ToArray();
        var (model, _, _) = Export(source);
        AssertShared(model);
        AssertNormals(source, model);
        var actual = model.LogicalMeshes[0].Primitives[0].GetVertexAccessor("NORMAL").AsVector3Array();
        if (preserveNormals)
        {
            Assert.Equal(originalNormals, actual);
        }
        else
        {
            foreach (var value in actual)
            {
                Assert.InRange(Vector3.Distance(Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ), value), 0, 0.00001f);
            }
        }
        Assert.Equal(originalNormals, source.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Normal));
    }

    /// <summary>Refuses complete unsupported source domains and preserves the unchanged compatibility GLB and its internal admission reason.</summary>
    /// <param name="capability">An independently introduced source behavior that the new ordinary adapter cannot represent.</param>
    [Theory]
    [InlineData("clip")]
    [InlineData("morph")]
    [InlineData("active-gs")]
    [InlineData("unknown-plugin")]
    [InlineData("different-palette")]
    [InlineData("mip-filter")]
    [InlineData("missing-image")]
    [InlineData("native-metadata")]
    [InlineData("invalid-material")]
    [InlineData("changed-corner")]
    public void UnsupportedCompleteDocumentsRetainCompatibility(string capability)
    {
        var source = RefusedSource(capability);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptDffForExport(source, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        var expected = GenericGlb(source);
        var (model, result, actual) = Export(source);
        Assert.Equal(expected, actual);
        Assert.Empty(result.Warnings);
        Assert.False(model.Extras is System.Text.Json.Nodes.JsonObject extras && extras.ContainsKey("multitoolSceneSource"));
        if (capability == "clip")
        {
            Assert.Equal("external selected clip", Assert.Single(model.LogicalAnimations).Name);
        }
        if (capability == "morph")
        {
            Assert.Equal(1, model.LogicalMeshes[0].Primitives[0].MorphTargetsCount);
        }
    }

    /// <summary>Cancels admission and the production exporter before creating a destination or changing borrowed source buffers.</summary>
    [Fact]
    public void CanceledExportPreservesSourceAndDoesNotCreateDestination()
    {
        var source = StaticSource();
        var vertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        var png = source.Textures[0].PngBytes!.ToArray();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var admission = Assert.Throws<OperationCanceledException>(() => DdmNeutralSceneAdapter.TryAdaptDffForExport(
            source, out _, out _, canceled.Token));
        Assert.Equal(canceled.Token, admission.CancellationToken);
        var destination = Path.Combine(_root, "must-not-exist");
        var failure = Assert.Throws<OperationCanceledException>(() => new GltfModelExporter().Export(source,
            new MeshExportRequest { OutputDirectory = destination, CancellationToken = canceled.Token }));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.False(Directory.Exists(destination));
        Assert.Equal(vertices, source.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(png, source.Textures[0].PngBytes);
    }

    /// <summary>Uses the existing independently owned Khronos validator on actual static, skin and BinMesh saved outputs.</summary>
    /// <returns>Completion after all three saved files pass the repository tool's existing bounded process and zero-issue checks.</returns>
    [Fact]
    public async Task SavedOrdinaryProfilesPassExistingKhronosValidator()
    {
        var validator = GbaGlbExportValidator.Require();
        foreach (var source in new[] { StaticSource(), SkinnedDffFixture.Prepare(SkinnedDffFixture.Build()), BinMeshSource() })
        {
            var (model, result, _) = Export(source);
            AssertShared(model);
            await GbaGlbExportValidator.ValidateAsync(validator, Assert.Single(result.OutputPaths), _testOutput);
        }
    }

    /// <summary>Keeps already prepared export buffers independent from later caller mutation of source vertices and PNG bytes.</summary>
    [Fact]
    public void ExportSnapshotOwnsOriginalBuffers()
    {
        var source = StaticSource(true);
        var vertex = source.Meshes[0].Primitives[0].Vertices[0];
        var png = source.Textures[0].PngBytes!.ToArray();
        Assert.True(DdmNeutralSceneAdapter.TryAdaptDffForExport(source, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        source.Meshes[0].Primitives[0].Vertices[0] = vertex with { Position = new Vector3(99) };
        source.Textures[0].PngBytes![0] = 0;
        Assert.Equal(vertex.Position, scene.Meshes[0].Primitives[0].Vertices[0].Position);
        Assert.Equal(png, scene.Images[0].CopyContent());
    }

    /// <summary>Publishes through the real exporter and parses exactly the saved file, retaining bounded byte counts for qualification.</summary>
    /// <param name="source">The complete borrowed prepared DFF source.</param>
    /// <returns>The parsed saved graph, actual result and unchanged saved bytes.</returns>
    private (ModelRoot Model, MeshExportResult Result, byte[] Bytes) Export(ModelDocument source)
    {
        var result = new GltfModelExporter().Export(source, new MeshExportRequest
        {
            OutputDirectory = Path.Combine(_root, Guid.NewGuid().ToString("N")), OutputStem = "chosen-name",
            BlenderHelperPath = "unused-dff-glb-helper", CancellationToken = TestContext.Current.CancellationToken
        });
        var path = Assert.Single(result.OutputPaths);
        Assert.Equal("chosen-name.glb", Path.GetFileName(path));
        var bytes = File.ReadAllBytes(path);
        Assert.NotEmpty(bytes);
        _testOutput.WriteLine("Saved GLB: {0}; source={1}; bytes={2}; sha256={3}",
            path, source.Name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        return (ModelRoot.ParseGLB(bytes), result, bytes);
    }

    /// <summary>Requires the actual Shared hierarchy builder's source descriptor, rather than mere use of its final encoder.</summary>
    /// <param name="model">The graph parsed from the saved output file.</param>
    private static void AssertShared(ModelRoot model) =>
        Assert.Equal("DFF", model.Extras!["multitoolSceneSource"]!["format"]!.GetValue<string>());

    /// <summary>Checks every compatibility instance's submitted corner normals against the fixture's one retained Shared source mesh.</summary>
    /// <param name="source">The original complete single-mesh source, optionally instanced by multiple hierarchy nodes.</param>
    /// <param name="actual">The graph parsed from the saved Shared output; identity is checked by separate assertions.</param>
    private static void AssertNormals(ModelDocument source, ModelRoot actual)
    {
        Assert.Single(source.Meshes);
        var actualMesh = Assert.Single(actual.LogicalMeshes);
        var expected = ModelRoot.ParseGLB(GenericGlb(source));
        Assert.NotEmpty(expected.LogicalMeshes);
        foreach (var expectedMesh in expected.LogicalMeshes)
        {
            Assert.Equal(expectedMesh.Primitives.Count, actualMesh.Primitives.Count);
            for (var primitive = 0; primitive < expectedMesh.Primitives.Count; primitive++)
            {
                var first = CornerNormals(expectedMesh.Primitives[primitive]);
                var second = CornerNormals(actualMesh.Primitives[primitive]);
                Assert.Equal(first.Length, second.Length);
                for (var index = 0; index < first.Length; index++)
                {
                    Assert.InRange(Vector3.Distance(first[index], second[index]), 0, 0.00001f);
                }
            }
        }
    }

    /// <summary>Expands the serialized triangle index stream without treating welded accessor rows as source-corner identities.</summary>
    /// <param name="primitive">A parsed saved primitive.</param>
    /// <returns>Normals in exact submitted triangle-corner order.</returns>
    private static Vector3[] CornerNormals(MeshPrimitive primitive)
    {
        var values = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
        return primitive.GetIndices().Select(index => values[(int)index]).ToArray();
    }

    /// <summary>Forces the unchanged compatibility graph while forwarding all original modeled domains without mutation.</summary>
    /// <param name="source">The original geometry, surfaces, rigs, selected clips and metadata.</param>
    /// <returns>The actual independently constructed compatibility GLB bytes.</returns>
    private static byte[] GenericGlb(ModelDocument source)
    {
        var copy = new ModelDocument
        {
            Name = source.Name, SourceKind = ModelSourceKind.Generic, PreserveVertexNormals = source.PreserveVertexNormals,
            NativeSource = source.NativeSource, TriangleCount = source.TriangleCount
        };
        copy.Scenes.AddRange(source.Scenes); copy.Nodes.AddRange(source.Nodes); copy.Meshes.AddRange(source.Meshes);
        copy.Skeletons.AddRange(source.Skeletons); copy.PerspectiveCameras.AddRange(source.PerspectiveCameras);
        copy.Animations.AddRange(source.Animations); copy.Materials.AddRange(source.Materials); copy.Textures.AddRange(source.Textures);
        copy.NativeMetadata.AddRange(source.NativeMetadata); copy.VisibilityGroups.AddRange(source.VisibilityGroups);
        return Assert.IsType<byte[]>(new GltfModelExporter().BuildGlbBytes(copy).GlbBytes);
    }

    /// <summary>Reads the GLB's actual JSON chunk without loading another exporter or comparing generated models to themselves.</summary>
    /// <param name="bytes">The complete saved GLB bytes.</param>
    /// <returns>A caller-owned parsed JSON document.</returns>
    private static JsonDocument GlbJson(byte[] bytes) =>
        JsonDocument.Parse(bytes.AsMemory(20, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4))));

    /// <summary>Checks the material's actual bound glTF texture/sampler plus its retained original DFF sampler word.</summary>
    /// <param name="root">The saved glTF root.</param><param name="material">The exact original material occurrence.</param>
    /// <param name="filter">Expected non-mip OpenGL minification and magnification value.</param>
    /// <param name="wrapU">Expected horizontal addressing.</param><param name="wrapV">Expected vertical addressing.</param>
    /// <param name="word">The complete original DFF sampler declaration.</param>
    private static void AssertSampler(JsonElement root, JsonElement material, int filter, int wrapU, int wrapV, uint word)
    {
        var textureIndex = material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32();
        var samplerIndex = root.GetProperty("textures")[textureIndex].GetProperty("sampler").GetInt32();
        var sampler = root.GetProperty("samplers")[samplerIndex];
        Assert.Equal(filter, sampler.GetProperty("magFilter").GetInt32());
        Assert.Equal(filter, sampler.GetProperty("minFilter").GetInt32());
        // glTF defaults omitted wrapS and wrapT to REPEAT (10497).
        Assert.Equal(wrapU, sampler.TryGetProperty("wrapS", out var wrapS) ? wrapS.GetInt32() : 10497);
        Assert.Equal(wrapV, sampler.TryGetProperty("wrapT", out var wrapT) ? wrapT.GetInt32() : 10497);
        var extras = material.GetProperty("extras");
        Assert.Equal(word, extras.GetProperty("neversoftRwTextureSampler").GetProperty("rawWord").GetUInt32());
        Assert.Equal(0, extras.GetProperty("neversoftRwGsAlpha").GetProperty("records")[0].GetProperty("gsAlpha").GetByte());
    }

    /// <summary>Authors geometry/material order independently from a complete original reversed BinMesh batch declaration.</summary>
    /// <returns>A real parsed and production-prepared synthetic source with two original opaque material occurrences.</returns>
    private static ModelDocument BinMeshSource()
    {
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(1, 3, 2, 1)];
        var payload = BinMeshDffFixture.Payload(0, (1, [1, 3, 2]), (0, [0, 1, 2]));
        return BinMeshDffFixture.Prepare(RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload])));
    }

    /// <summary>Uses actual DFF parsing and material/geometry preparation with one small owned PNG companion.</summary>
    /// <param name="preserveNormals">The original normal-export option.</param>
    /// <param name="clump">Optional independently authored parsed-source changes, otherwise the complete encoded fixture.</param>
    /// <returns>The same prepared source shape used by production.</returns>
    private static ModelDocument StaticSource(bool preserveNormals = false, RwDffClump? clump = null)
    {
        clump ??= RwDffFile.Parse(DffThumbnailCompanionFixture.BuildDff());
        var png = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build()).Textures[0].PngBytes;
        var source = new ModelDocument
        {
            Name = "ordinary-dff", SourceKind = ModelSourceKind.RenderWareDff, PreserveVertexNormals = preserveNormals,
            NativeSource = new RenderWareDffNativeSource(clump, _ => png)
        };
        RwGeometryWriter.PopulateRwDff(source, clump, _ => png);
        return source;
    }

    /// <summary>Replaces only the explicitly authored source geometry while preserving parser eligibility, frames and atomics.</summary>
    /// <param name="source">The original complete fixture clump.</param><param name="geometry">The single complete replacement geometry.</param>
    /// <returns>A source clump with unchanged frame/atomic identities.</returns>
    private static RwDffClump Clump(RwDffClump source, RwGeometry geometry) => new()
    {
        Frames = source.Frames, Atomics = source.Atomics, Geometries = [geometry],
        NativePreviewUnsupportedReason = source.NativePreviewUnsupportedReason
    };

    /// <summary>Authors complete replacement corner/material arrays while retaining all other original geometry declarations.</summary>
    /// <param name="source">The complete original geometry.</param><param name="positions">Optional original position domain.</param>
    /// <param name="normals">Optional complete normals.</param><param name="uvs">Optional complete UVs.</param>
    /// <param name="colors">Optional complete eight-bit source colors.</param>
    /// <param name="triangles">Optional source triangle/material records.</param><param name="materials">Optional original material occurrences.</param>
    /// <returns>A complete source geometry with the specified authored arrays.</returns>
    private static RwGeometry Geometry(RwGeometry source, Vector3[]? positions = null, Vector3[]? normals = null,
        Vector2[]? uvs = null, RwTriangle[]? triangles = null, RwMaterial[]? materials = null,
        RwVertexColor[]? colors = null) => new()
    {
        Flags = source.Flags, Vertices = positions ?? source.Vertices, Normals = normals ?? source.Normals,
        UVs = uvs ?? source.UVs, Colors = colors ?? source.Colors, Triangles = triangles ?? source.Triangles,
        Materials = materials ?? source.Materials, BoundingSphere = source.BoundingSphere,
        SourceMorphTargetCount = source.SourceMorphTargetCount, SourceBinMesh = source.SourceBinMesh
    };

    /// <summary>Authors one original sampler/GS declaration without replacing its texture name, mask or surface values.</summary>
    /// <param name="source">The complete original textured material.</param><param name="sampler">The exact source sampler word.</param>
    /// <param name="gs">An optional original active GS declaration used by refusal tests.</param>
    /// <returns>A complete original material occurrence.</returns>
    private static RwMaterial Material(RwMaterial source, uint sampler, byte? gs = null) => new()
    {
        R = source.R, G = source.G, B = source.B, A = source.A, TextureName = source.TextureName, MaskName = source.MaskName,
        TextureSampler = new RwTextureSampler(sampler), Ambient = source.Ambient, Specular = source.Specular,
        Diffuse = source.Diffuse, GsAlpha = gs ?? source.GsAlpha, GsAlphaFix = source.GsAlphaFix
    };

    /// <summary>Introduces one complete unsupported behavior without removing selected clips or repairing source state.</summary>
    /// <param name="capability">The independently requested unsupported domain.</param>
    /// <returns>The unchanged prepared source except for the specified explicit source-domain mutation.</returns>
    private static ModelDocument RefusedSource(string capability)
    {
        ModelDocument source;
        if (capability is "clip" or "different-palette")
        {
            source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        }
        else if (capability == "unknown-plugin")
        {
            source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build("unknown-before"));
        }
        else
        {
            source = StaticSource();
        }
        var clump = ((RenderWareDffNativeSource)source.NativeSource!).Clump;
        switch (capability)
        {
            case "clip":
                var animation = new ModelAnimation { Name = "external selected clip" };
                animation.Channels.Add(new ModelAnimationChannel
                {
                    SkeletonIndex = 0, BoneIndex = 0, Property = ModelAnimationProperty.Translation,
                    Times = [0, 1], Values = [0, 0, 0, 1, 0, 0]
                });
                source.Animations.Add(animation);
                break;
            case "morph":
                var original = source.Meshes[0].Primitives[0];
                source.Meshes[0].Primitives[0] = new ModelPrimitive
                {
                    Name = original.Name, MaterialIndex = original.MaterialIndex, Vertices = original.Vertices,
                    Indices = original.Indices, MorphTargets = [new ModelMorphTarget
                    { Name = "original target", PositionDeltas = Enumerable.Repeat(Vector3.UnitZ, original.Vertices.Length).ToArray() }]
                };
                break;
            case "active-gs":
                clump.Geometries[0].Materials[0] = Material(clump.Geometries[0].Materials[0], 0x00001102u, 0x44);
                source.Materials[0].NativeMetadata.Clear();
                source.Materials[0].NativeMetadata.Add(new RwGsAlphaRenderMetadata(0x44, 0, false, false, true, "fixture"));
                break;
            case "different-palette":
                clump.Atomics[0].SkinData!.Bones[1] = new RwSkinBone(999, 1, 1, Matrix4x4.Identity);
                break;
            case "mip-filter":
                clump.Geometries[0].Materials[0] = Material(clump.Geometries[0].Materials[0], 0x00001103u);
                break;
            case "missing-image": source.Textures.Clear(); break;
            case "native-metadata": source.NativeMetadata.Add(new RwGsAlphaRenderMetadata(0, 0, false, false, false, null)); break;
            case "invalid-material":
                var primitive = source.Meshes[0].Primitives[0];
                source.Meshes[0].Primitives[0] = new ModelPrimitive
                { Name = primitive.Name, MaterialIndex = -1, Vertices = primitive.Vertices, Indices = primitive.Indices };
                break;
            case "changed-corner":
                var vertices = source.Meshes[0].Primitives[0].Vertices;
                vertices[0] = vertices[0] with { Normal = Vector3.UnitX };
                break;
        }
        return source;
    }
}
