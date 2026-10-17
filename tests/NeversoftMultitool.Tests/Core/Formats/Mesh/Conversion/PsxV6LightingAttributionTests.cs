// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Preserves source lighting across material batching without changing existing interchange output.</summary>
public sealed class PsxV6LightingAttributionTests(TestPaths paths)
{
    private static readonly bool?[] SourceModes = [true, true, true, false, false, false];
    private static readonly byte[] AttributeModes = [1, 1, 1, 0, 0, 0];
    private const string ControlHash = "f0a21ad6bcfe1708f01109748be4c0f300c7765477bf7879ff264fe748dc5313";

    /// <summary>Uses source mesh mode even when face flags, white colors and shared materials cannot distinguish it.</summary>
    /// <param name="skinned">Combines both source meshes in one material bucket when true.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwningMeshLightingSurvivesCornerEmissionAndMaterialBatching(bool skinned)
    {
        var document = CreateDocument(skinned);
        var primitives = document.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        Assert.Equal(SourceModes, primitives.SelectMany(static primitive => primitive.Vertices)
            .Select(static vertex => vertex.PsxDynamicLighting));
        Assert.Single(document.Materials);
        Assert.All(primitives, static primitive => Assert.Equal(0, primitive.MaterialIndex));
        Assert.All(primitives.SelectMany(static primitive => primitive.Vertices),
            static vertex => Assert.Equal(Vector4.One, vertex.Color));
        if (skinned)
        {
            Assert.Single(primitives);
            Assert.Equal(6, primitives[0].Skin!.Influences.Length);
        }
    }

    /// <summary>Carries a typed, owned scalar domain while leaving interpretation to an explicitly admitted renderer.</summary>
    /// <param name="skinned">Selects combined skin emission or independent rigid meshes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdapterRetainsExactSourceFlagsWithoutOrdinaryRenderAdmission(bool skinned)
    {
        var document = CreateDocument(skinned);
        Assert.True(PsxV6SceneAdapter.TryAdapt(document, "fixture:v6-lighting", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var primitives = scene.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        var values = new List<byte>();
        foreach (var primitive in primitives)
        {
            var attribute = Assert.Single(primitive.Attributes);
            Assert.Equal("neversoft.psx.v6.dynamic-lighting", attribute.Semantic);
            Assert.Equal(SceneAttributeDomain.Vertex, attribute.Domain);
            Assert.Equal(SceneAttributeComponentType.UInt8, attribute.ComponentType);
            Assert.Equal(1, attribute.Components);
            Assert.Equal(1, attribute.ByteStride);
            Assert.False(attribute.Normalized);
            Assert.Equal(primitive.Vertices.Count, attribute.Count);
            values.AddRange(attribute.CopyContent());
        }
        Assert.Equal(AttributeModes, values);
        Assert.Throws<InvalidDataException>(() => SceneValidation.Validate(scene, TestContext.Current.CancellationToken));
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene,
            cancellationToken: TestContext.Current.CancellationToken);
        var pose = evaluator.CreateWorkspace(0, 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);
        var original = document.Meshes[0].Primitives[0].Vertices[0];
        document.Meshes[0].Primitives[0].Vertices[0] = original with { PsxDynamicLighting = false };
        Assert.Equal((byte)1, primitives[0].Attributes[0].GetTupleBytes(0)[0]);
    }

    /// <summary>Proves the internal flag does not enter public JSON or alter the legacy GLB carriers and welding.</summary>
    /// <param name="skinned">Selects the rigid or skinned compatibility writer.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingJsonAndGlbRemainByteIdenticalWithoutAttribution(bool skinned)
    {
        var document = CreateDocument(skinned);
        var exporter = new GltfModelExporter();
        var (attributed, beforeTriangles) = exporter.BuildGlbBytes(document);
        Assert.NotNull(attributed);
        foreach (var primitive in document.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            for (var index = 0; index < primitive.Vertices.Length; index++)
            {
                var vertex = primitive.Vertices[index];
                var cleared = vertex with { PsxDynamicLighting = null };
                Assert.Equal(JsonSerializer.Serialize(cleared), JsonSerializer.Serialize(vertex));
                primitive.Vertices[index] = cleared;
            }
        }
        var (unattributed, afterTriangles) = exporter.BuildGlbBytes(document);
        Assert.Equal(beforeTriangles, afterTriangles);
        Assert.Equal(attributed, unattributed);
        if (paths.GoldenFilesDir is { } goldens)
        {
            var output = Path.GetFullPath(Path.Combine(goldens, "..", "..", "..", "TestOutput", "psx-v6-lighting-attribution"));
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, skinned ? "skinned.glb" : "rigid.glb"), attributed);
        }
    }

    /// <summary>Distinguishes a known false value from an unknown generated corner instead of defaulting both to unlit.</summary>
    [Fact]
    public void IncompleteLightingDomainRefusesWithoutMutatingTheSource()
    {
        var document = CreateDocument(true);
        var primitive = document.Meshes[0].Primitives[0];
        primitive.Vertices[1] = primitive.Vertices[1] with { PsxDynamicLighting = null };
        var before = primitive.Vertices.ToArray();
        Assert.False(PsxV6SceneAdapter.TryAdapt(document, "fixture:partial", out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("Partial v6 source lighting", reason);
        Assert.Equal(before, primitive.Vertices);
    }

    /// <summary>Leaves the preexisting interpretation of other PSX revisions untouched.</summary>
    /// <param name="skinned">Selects the existing rigid or skin-emission path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OtherVersionsDoNotAcquireInferredV6Lighting(bool skinned)
    {
        var document = CreateDocument(skinned, 4);
        Assert.All(document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices), static vertex => Assert.Null(vertex.PsxDynamicLighting));
    }

    /// <summary>Retains unknown attribution for emitted or generated data whose source lighting was never declared.</summary>
    [Fact]
    public void EntirelyUnknownDomainRemainsStructuralWithoutInventedFlags()
    {
        var document = CreateDocument(true);
        foreach (var primitive in document.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            for (var index = 0; index < primitive.Vertices.Length; index++)
            {
                primitive.Vertices[index] = primitive.Vertices[index] with { PsxDynamicLighting = null };
            }
        }
        Assert.True(PsxV6SceneAdapter.TryAdapt(document, "fixture:unknown", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.All(scene.Meshes.SelectMany(static mesh => mesh.Primitives), static primitive => Assert.Empty(primitive.Attributes));
    }

    /// <summary>Exercises the actual v6 reader, companions, skinned emitter and direct adapter for one original model.</summary>
    /// <remarks>This checks retained source state and structural CPU preparation, not game lighting or native rendering fidelity.</remarks>
    [Fact]
    public void OriginalControlModelRetainsEveryAttributedCornerThroughDirectAdaptation()
    {
        var path = paths.SampleBuildsDir is { } root ? Path.Combine(root,
            "Spider-Man (2001-8-20, PC - Final)", "Setup", "data", "data", "control.PSX") : null;
        Assert.SkipWhen(path is null || !File.Exists(path), "The fixed PC control.PSX fixture is unavailable.");
        Assert.Equal(ControlHash, SourceHash(path));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path), FileName = "control.PSX", OutputStem = "control",
            SourceKind = ModelSourceKind.Psx, CancellationToken = TestContext.Current.CancellationToken
        });
        var source = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.Equal(6, source.File.Version);
        Assert.NotNull(source.PshFile);
        Assert.Equal(16, source.File.Meshes.Count(static mesh => mesh.UsesDynamicLighting));
        Assert.Equal(3389, document.TriangleCount);
        Assert.Single(document.Skeletons);
        Assert.True(PsxV6SceneAdapter.TryAdapt(document, "fixture:" + ControlHash, out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var corners = 0;
        foreach (var primitive in Assert.Single(scene.Meshes).Primitives)
        {
            var attribute = Assert.Single(primitive.Attributes);
            Assert.Equal(PsxV6SceneAdapter.DynamicLightingSemantic, attribute.Semantic);
            Assert.All(attribute.CopyContent(), static value => Assert.Equal((byte)1, value));
            corners += attribute.Count;
        }
        Assert.Equal(10167, corners);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene,
            cancellationToken: TestContext.Current.CancellationToken);
        var pose = evaluator.CreateWorkspace(0, 16 * 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);
        Assert.Equal(ControlHash, SourceHash(path));
    }

    /// <summary>Authors two same-material white triangles with distinct source lighting modes.</summary>
    /// <param name="skinned">Uses the original combined-character writer when true.</param>
    /// <param name="version">The source revision, without altering any lighting rules.</param>
    /// <returns>The production writer's emitted document, including original source identity.</returns>
    private static ModelDocument CreateDocument(bool skinned, ushort version = 6)
    {
        var file = new PsxMeshFile
        {
            Version = version, HasHierarchy = skinned, IsSuperModel = skinned,
            ScaleDivisor = 1, TranslationDivisor = 1,
            Objects = [new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 },
                new PsxMeshObject { MeshIndex = 1, ParentIndex = -1 }],
            Meshes = [CreateMesh(true, 0), CreateMesh(false, 3)],
            MeshNameHashes = [1, 2], TextureHashes = []
        };
        var document = new ModelDocument
        {
            Name = "lighting", SourceKind = ModelSourceKind.Psx, PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file,
                _ => throw new InvalidOperationException("Untextured fixture must not resolve companions."), null)
        };
        PsxGeometryWriter.PopulatePsx(document, file, null);
        return document;
    }

    /// <summary>Uses a whole-mesh lighting flag and a sufficient original normal domain with an unflagged face.</summary>
    /// <param name="lit">The authored mesh lighting mode.</param>
    /// <param name="offset">Separates triangle positions without affecting material identity.</param>
    /// <returns>One source mesh whose face and color values cannot be used to guess its lighting.</returns>
    private static PsxMesh CreateMesh(bool lit, float offset) => new()
    {
        Flags = lit ? 4u : 0u, VertexCount = 3, HasPerVertexNormals = true, LodNextMeshIndex = ushort.MaxValue,
        Vertices = [new PsxVertex { X = offset }, new PsxVertex { X = offset + 1 }, new PsxVertex { X = offset, Y = 1 }],
        Normals = [new PsxNormal { Z = 1 }, new PsxNormal { Z = 1 }, new PsxNormal { Z = 1 }, new PsxNormal { Z = 1 }],
        Faces = [new PsxFace { Index0 = 0, Index1 = 1, Index2 = 2, NormalIndex = 3, R = 255, G = 255, B = 255 }]
    };

    /// <summary>Hashes the exact original fixture without opening a writable handle or copying its payload.</summary>
    /// <param name="path">The fixed original source file.</param>
    /// <returns>The lowercase SHA256 identity used before and after adaptation.</returns>
    private static string SourceHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
