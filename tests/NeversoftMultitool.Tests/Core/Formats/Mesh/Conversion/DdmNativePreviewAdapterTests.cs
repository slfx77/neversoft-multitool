using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks direct DDM preview normals against the established SharpGLTF writer and keeps preview gates separate.</summary>
public sealed class DdmNativePreviewAdapterTests
{
    /// <summary>Equal model labels retain distinct supplied inputs while legacy and export adapters remain source-neutral.</summary>
    [Fact]
    public void NativeInspectionRetainsSuppliedSourceIdentityWithoutChangingExport()
    {
        var source = Document();
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ), [0, 1, 2]));
        const string firstPath = "C:/fixtures/first/controller.DDM";
        const string secondPath = "C:/fixtures/second/controller.DDM";
        var token = TestContext.Current.CancellationToken;

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, firstPath,
            out var first, out var reason, token), reason);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, secondPath,
            out var second, out reason, token), reason);
        Assert.Equal(firstPath, first.SourceIdentity);
        Assert.Equal(secondPath, second.SourceIdentity);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal(PreviewCornerNormals(first), PreviewCornerNormals(second));
        Assert.Null(first.SourceProvenance);

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var legacy, out reason, token), reason);
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(source, out var export, out reason, token), reason);
        Assert.Null(legacy.SourceIdentity);
        Assert.Null(export.SourceIdentity);
        Assert.Equal(PreviewCornerNormals(first), PreviewCornerNormals(legacy));
    }

    /// <summary>Counts complete referenced vertices once across same-material primitives while retaining source ownership.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectNormalsMatchNativeWeldingAndMaterialGroups(bool preserveNormals)
    {
        var source = Document(preserveNormals);
        source.Materials.Add(new RenderMaterial { Name = "other", BaseColor = new Vector4(0.5f) });
        var first = Triangle(Vector3.UnitZ);
        var distinctUv = Triangle(Vector3.UnitZ).Select(static vertex => vertex with { TexCoord = Vector2.One });
        source.Meshes[0].Primitives.Add(Primitive(0, [.. first, .. first], [0, 1, 2, 3, 4, 5]));
        source.Meshes[0].Primitives.Add(Primitive(0,
            [.. first, .. distinctUv, .. Triangle(Vector3.UnitY), new ModelVertex(Vector3.Zero, Vector3.UnitX, Vector4.One, new Vector2(2))],
            [0, 1, 2, 3, 4, 5, 6, 7, 8]));
        source.Meshes[0].Primitives.Add(Primitive(1, Triangle(Vector3.UnitX), [0, 1, 2]));
        var originalVertices = source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Vertices).ToArray();

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(source, out var export, out reason,
            TestContext.Current.CancellationToken), reason);
        AssertNativeParity(source, preview);

        var expected = preserveNormals ? Vector3.UnitZ : Vector3.Normalize(2 * Vector3.UnitZ + Vector3.UnitY);
        Assert.Equal(expected, preview.Meshes[0].Primitives[0].Vertices[0].Normal);
        Assert.Equal(preserveNormals ? Vector3.UnitX : expected, preview.Meshes[0].Primitives[1].Vertices[9].Normal);
        Assert.Equal(Vector3.UnitX, preview.Meshes[0].Primitives[2].Vertices[0].Normal);
        Assert.Equal(originalVertices.Select(static vertex => vertex.Normal),
            export.Meshes[0].Primitives.SelectMany(static primitive => primitive.Vertices).Select(static vertex => vertex.Normal));
        Assert.Equal(originalVertices, source.Meshes[0].Primitives.SelectMany(static primitive => primitive.Vertices));

        // Repeated preparation starts from unchanged authored normals, never from a prior preview's averages.
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var repeated, out reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(PreviewCornerNormals(preview), PreviewCornerNormals(repeated));
    }

    /// <summary>Uses the existing midpoint-to-even 1/1024-unit position buckets at both sides of zero.</summary>
    [Theory]
    [InlineData(0.5f, true)]
    [InlineData(-0.5f, true)]
    [InlineData(0.501f, false)]
    [InlineData(-0.501f, false)]
    public void QuantizedPositionGroupsMatchNativeWriter(float quantizedOffset, bool grouped)
    {
        var source = Document();
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ), [0, 1, 2]));
        source.Meshes[0].Primitives.Add(Primitive(0,
            Triangle(Vector3.UnitY, new Vector3(quantizedOffset / 1024f, 0, 0)), [0, 1, 2]));

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        AssertNativeParity(source, preview);
        Assert.Equal(grouped ? Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ) : Vector3.UnitZ,
            preview.Meshes[0].Primitives[0].Vertices[0].Normal);
    }

    /// <summary>Opposing votes keep authored normals unless the summed direction exceeds the existing threshold.</summary>
    [Theory]
    [InlineData(0f, false)]
    [InlineData(0.0005f, false)]
    [InlineData(0.002f, true)]
    public void OpposingVotesPreserveTheNativeNearZeroRule(float residual, bool smooth)
    {
        var source = Document();
        var opposed = Vector3.Normalize(new Vector3(0, residual, -1));
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ), [0, 1, 2]));
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(opposed), [0, 1, 2]));

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        AssertNativeParity(source, preview);
        Assert.Equal(smooth ? Vector3.Normalize(Vector3.UnitZ + opposed) : Vector3.UnitZ,
            preview.Meshes[0].Primitives[0].Vertices[0].Normal);
        Assert.Equal(smooth ? Vector3.Normalize(Vector3.UnitZ + opposed) : opposed,
            preview.Meshes[0].Primitives[1].Vertices[0].Normal);
    }

    /// <summary>Invalid material indices share one fallback vote group while a separate mesh remains isolated.</summary>
    [Fact]
    public void FallbackMaterialsShareVotesOnlyWithinTheirMesh()
    {
        var source = Document();
        source.Meshes[0].Primitives.Add(Primitive(-1, Triangle(Vector3.UnitZ), [0, 1, 2]));
        source.Meshes[0].Primitives.Add(Primitive(99, Triangle(Vector3.UnitY), [0, 1, 2]));
        var separate = new ModelMesh { Name = "separate" };
        separate.Primitives.Add(Primitive(-1, Triangle(Vector3.UnitX), [0, 1, 2]));
        source.Meshes.Add(separate);
        source.Nodes.Add(new ModelNode { Name = "separate", MeshIndex = 1 });

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ), preview.Meshes[0].Primitives[0].Vertices[0].Normal);
        Assert.Equal(preview.Meshes[0].Primitives[0].Vertices[0].Normal, preview.Meshes[0].Primitives[1].Vertices[0].Normal);
        Assert.Equal(Vector3.UnitX, preview.Meshes[1].Primitives[0].Vertices[0].Normal);
    }

    /// <summary>Companion texture indices do not imply a rendering order or a blend effect.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    public void TextureIndicesDoNotImplyDrawRanks(uint drawOrder)
    {
        var source = Surface(0, drawOrder, string.Empty);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.NotNull(preview);
    }

    /// <summary>Blend-specific materials retain compatibility preview without changing the established export admission.</summary>
    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    [InlineData(99u)]
    public void BlendEffectsRejectOnlyNativePreview(uint blendMode)
    {
        var source = Surface(blendMode, 0, string.Empty);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(preview);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(source, out _, out reason, TestContext.Current.CancellationToken), reason);
    }

    /// <summary>Missing and invalid bindings cannot silently erase named source textures in the native pilot.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(0)]
    public void UnresolvedNamedTextureRejectsOnlyNativePreview(int? textureIndex)
    {
        var source = Surface(0, 1, "missing-texture");
        source.Materials[0].TextureIndex = textureIndex;
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(preview);
        Assert.Contains("unresolved named", reason, StringComparison.Ordinal);
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(source, out _, out reason, TestContext.Current.CancellationToken), reason);
    }

    /// <summary>A named texture with independently declared source alpha retains its binding and bytes.</summary>
    [Fact]
    public void ResolvedNamedTextureRemainsEligible()
    {
        var source = Surface(0, 2, "resolved-texture");
        using var image = new Image<Rgba32>(1, 1, new Rgba32(32, 64, 96, 255));
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        var bytes = encoded.ToArray();
        source.Textures.Add(new ModelTexture { Name = "resolved-texture", PngBytes = bytes });
        source.Materials[0].TextureIndex = 0;
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out _, out var missingState,
            TestContext.Current.CancellationToken));
        Assert.Contains("alpha state", missingState, StringComparison.Ordinal);
        var metadata = Assert.IsType<DdmBlendRenderMetadata>(Assert.Single(source.Materials[0].NativeMetadata));
        source.Materials[0].NativeMetadata[0] = metadata with
        {
            SourceAlphaMode = DdmSourceAlphaMode.Opaque, SourceAlphaBits = 0, PsxTextureFlags = 0
        };

        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(source, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(bytes, Assert.Single(preview.Images).CopyContent());
        Assert.NotNull(Assert.Single(preview.Materials).Texture);
    }

    /// <summary>Cancellation cannot publish an admitted preview even when authored normals bypass smoothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledPreparationCannotPublishNormals(bool preserveNormals)
    {
        var source = Document(preserveNormals);
        source.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ), [0, 1, 2]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => DdmNeutralSceneAdapter.TryAdaptForNativePreview(
            source, out _, out _, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => DdmNeutralSceneAdapter.TryAdaptForNativePreview(
            source, "C:/fixtures/controller.DDM", out _, out _, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => DdmNormalSmoothing.Create(
            source.Meshes[0], source.Materials.Count, cancellation.Token));
        Assert.All(source.Meshes[0].Primitives[0].Vertices, static vertex => Assert.Equal(Vector3.UnitZ, vertex.Normal));
    }

    /// <summary>Compares direct normals with the separate native MeshBuilder and normal-smoothing path by triangle corner.</summary>
    private static void AssertNativeParity(ModelDocument source, SharedModelDocument preview)
    {
        var nativeSource = new ModelDocument
        {
            Name = source.Name, SourceKind = ModelSourceKind.Generic, PreserveVertexNormals = source.PreserveVertexNormals
        };
        nativeSource.Meshes.AddRange(source.Meshes);
        nativeSource.Nodes.AddRange(source.Nodes);
        nativeSource.Materials.AddRange(source.Materials);
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(nativeSource);
        Assert.NotNull(bytes);
        var actual = PreviewCornerNormals(preview);
        Assert.Equal(triangles * 3, actual.Length);
        var expected = ModelRoot.ParseGLB(bytes).LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive =>
            {
                var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
                return primitive.GetIndices().Select(index => normals[(int)index]);
            }).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.InRange(Vector3.Distance(expected[index], actual[index]), 0, 0.00001f);
        }
    }

    /// <summary>Expands direct vertex normals in source triangle order without welding source identities.</summary>
    private static Vector3[] PreviewCornerNormals(SharedModelDocument preview) => preview.Meshes
        .SelectMany(static mesh => mesh.Primitives)
        .SelectMany(static primitive => primitive.Indices.Select(index => primitive.Vertices[index].Normal)).ToArray();

    /// <summary>Creates an ordinary static document whose single mesh has no triangles until the test supplies them.</summary>
    private static ModelDocument Document(bool preserveNormals = false)
    {
        var document = new ModelDocument
        {
            Name = "native-preview", SourceKind = ModelSourceKind.Ddm, PreserveVertexNormals = preserveNormals
        };
        document.Materials.Add(new RenderMaterial { Name = "surface" });
        document.Meshes.Add(new ModelMesh { Name = "mesh" });
        document.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 0 });
        return document;
    }

    /// <summary>Creates one complete authored triangle with a common unit normal and optional position offset.</summary>
    private static ModelVertex[] Triangle(Vector3 normal, Vector3 offset = default) =>
    [
        new(offset, normal, Vector4.One, Vector2.Zero),
        new(Vector3.UnitX + offset, normal, Vector4.One, Vector2.Zero),
        new(Vector3.UnitY + offset, normal, Vector4.One, Vector2.Zero)
    ];

    /// <summary>Retains exact source vertices and indices for material-local vote checks.</summary>
    private static ModelPrimitive Primitive(int materialIndex, ModelVertex[] vertices, int[] indices) => new()
    {
        Name = "triangles", MaterialIndex = materialIndex, Vertices = vertices, Indices = indices
    };

    /// <summary>Authors a material extension independently of texture decoding to discriminate preview admission.</summary>
    private static ModelDocument Surface(uint blendMode, uint drawOrder, string textureName)
    {
        var document = Document();
        document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(
            blendMode, drawOrder, textureName, 255, 255, 255, 255));
        document.Meshes[0].Primitives.Add(Primitive(0, Triangle(Vector3.UnitZ), [0, 1, 2]));
        return document;
    }
}
