using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the ordinary DDM adapter after real native geometry and texture preparation.</summary>
/// <param name="paths">Locates the external corpus without copying private fixtures.</param>
public sealed class DdmNeutralSceneAdapterTests(TestPaths paths)
{
    /// <summary>Retains same-name raw/additive PNGs, native material records and exact triangle domains.</summary>
    [Fact]
    public void NativePreparedDdmPreservesGeometryTexturesAndBlendMetadata()
    {
        var document = Fixture();
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(document, out var scene, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Equal(2, scene.Images.Count);
        Assert.Equal("shared", scene.Images[0].Name);
        Assert.Equal("shared", scene.Images[1].Name);
        Assert.NotEqual(SHA256.HashData(scene.Images[0].CopyContent()), SHA256.HashData(scene.Images[1].CopyContent()));
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        var model = ModelRoot.ParseGLB(bytes);
        Assert.Equal(2, triangles);
        Assert.Equal("DDM", model.Extras!["multitoolSceneSource"]!["format"]!.GetValue<string>());
        Assert.Equal(2, model.LogicalImages.Count);
        for (var index = 0; index < scene.Images.Count; index++)
        {
            Assert.Equal(scene.Images[index].CopyContent(), model.LogicalImages[index].Content.Content.ToArray());
        }
        for (var mesh = 0; mesh < document.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < document.Meshes[mesh].Primitives.Count; primitive++)
            {
                var source = document.Meshes[mesh].Primitives[primitive];
                var output = model.LogicalMeshes[mesh].Primitives[primitive];
                Assert.Equal(source.Indices.Select(static index => (uint)index), output.GetIndices());
                Assert.Equal(source.Vertices.Select(static vertex => vertex.Position), output.GetVertexAccessor("POSITION").AsVector3Array());
                Assert.Equal(EncodingType.UNSIGNED_SHORT, output.GetVertexAccessor("COLOR_0").Encoding);
            }
        }
        Assert.Equal(1u, model.LogicalMaterials[1].Extras!["neversoftDdmBlend"]!["records"]![0]!["blendMode"]!.GetValue<uint>());
        Assert.Equal(37u, model.LogicalMaterials[1].Extras!["neversoftDdmBlend"]!["records"]![0]!["drawOrder"]!.GetValue<uint>());
        Assert.Equal("shared", model.LogicalMaterials[1].Extras!["neversoftDdmBlend"]!["records"]![0]!["textureName"]!.GetValue<string>());
        Assert.Equal(AlphaMode.BLEND, model.LogicalMaterials[1].Alpha);
        var nativeCopy = CopyWithSourceKind(document, ModelSourceKind.Generic);
        var (nativeBytes, nativeTriangles) = new GltfModelExporter().BuildGlbBytes(nativeCopy);
        Assert.NotNull(nativeBytes);
        Assert.Equal(nativeTriangles, triangles);
        Assert.Equal(model.LogicalMaterials.Select(static material => material.Alpha),
            ModelRoot.ParseGLB(nativeBytes).LogicalMaterials.Select(static material => material.Alpha));
    }

    /// <summary>Preserves native smoothing votes when repeated triangle corners remain independently indexed.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void RepeatedCornersMatchNativeNormalSmoothing(bool preserveNormals, bool separatePrimitives, bool separateMaterials)
    {
        var source = new ModelDocument
        {
            Name = "duplicate-normal-votes", SourceKind = ModelSourceKind.Ddm,
            PreserveVertexNormals = preserveNormals
        };
        source.Materials.Add(new RenderMaterial { Name = "surface" });
        var vertices = new List<ModelVertex>();
        foreach (var normal in new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitY })
        {
            foreach (var position in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
            {
                vertices.Add(new ModelVertex(position, normal, Vector4.One, Vector2.Zero));
            }
        }
        var primitive = new ModelPrimitive
        {
            Name = "repeated", MaterialIndex = 0, Vertices = vertices.ToArray(),
            Indices = Enumerable.Range(0, vertices.Count).ToArray()
        };
        var mesh = new ModelMesh { Name = "mesh" };
        if (separatePrimitives)
        {
            if (separateMaterials)
            {
                source.Materials.Add(new RenderMaterial { Name = "other", BaseColor = new Vector4(0.5f) });
            }
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = "repeated", MaterialIndex = 0, Vertices = primitive.Vertices[..6],
                Indices = [0, 1, 2, 3, 4, 5]
            });
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = "other-normal", MaterialIndex = separateMaterials ? 1 : 0,
                Vertices = primitive.Vertices[6..], Indices = [0, 1, 2]
            });
        }
        else
        {
            mesh.Primitives.Add(primitive);
        }
        source.Meshes.Add(mesh);
        source.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 0 });
        var (neutralBytes, neutralTriangles) = new GltfModelExporter().BuildGlbBytes(source);
        var (nativeBytes, nativeTriangles) = new GltfModelExporter().BuildGlbBytes(CopyWithSourceKind(source, ModelSourceKind.Generic));
        Assert.NotNull(neutralBytes);
        Assert.NotNull(nativeBytes);
        Assert.Equal(nativeTriangles, neutralTriangles);
        var neutral = ModelRoot.ParseGLB(neutralBytes).LogicalMeshes[0];
        var native = ModelRoot.ParseGLB(nativeBytes).LogicalMeshes[0];
        Assert.Equal(9, neutral.Primitives.Sum(static item => item.GetVertexAccessor("POSITION").Count));
        Assert.Equal(mesh.Primitives.Count, neutral.Primitives.Count);
        for (var index = 0; index < mesh.Primitives.Count; index++)
        {
            Assert.Equal(mesh.Primitives[index].Indices.Select(static corner => (uint)corner), neutral.Primitives[index].GetIndices());
        }
        var actual = TriangleNormals(neutral);
        var expected = TriangleNormals(native);
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.InRange(Vector3.Distance(expected[index], actual[index]), 0, 0.00001f);
        }
        Assert.Equal(vertices, mesh.Primitives.SelectMany(static item => item.Vertices));
    }

    /// <summary>Expands normals in native triangle order without repeatedly decoding each accessor.</summary>
    private static Vector3[] TriangleNormals(SharpGLTF.Schema2.Mesh mesh) => mesh.Primitives.SelectMany(static primitive =>
    {
        var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
        return primitive.GetIndices().Select(index => normals[(int)index]);
    }).ToArray();

    /// <summary>Retains the exact native rejection path when a degenerate triangle could alter smoothing votes.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    public void CoincidentTriangleCornersKeepTheNativeWriter(int first, int second)
    {
        var document = Fixture();
        var original = document.Meshes[0].Primitives[0];
        var extra = original.Vertices.Select((vertex, index) => vertex with
        {
            Normal = Vector3.UnitY, TexCoord = new Vector2(index)
        }).ToArray();
        extra[second] = extra[second] with { Position = extra[first].Position };
        document.Meshes[0].Primitives[0] = new ModelPrimitive
        {
            Name = original.Name, MaterialIndex = original.MaterialIndex,
            Vertices = [.. original.Vertices, .. extra], Indices = [0, 1, 2, 3, 4, 5]
        };
        Assert.False(DdmNeutralSceneAdapter.TryAdapt(document, out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("coincident", reason, StringComparison.Ordinal);
        var (actual, actualTriangles) = new GltfModelExporter().BuildGlbBytes(document);
        var (expected, expectedTriangles) = new GltfModelExporter().BuildGlbBytes(CopyWithSourceKind(document, ModelSourceKind.Generic));
        Assert.NotNull(actual);
        Assert.NotNull(expected);
        Assert.Equal(expectedTriangles, actualTriangles);
        Assert.Equal(expected, actual);
    }

    /// <summary>Compares five external THPS2X frontend sources against the same ordinary document's native writer.</summary>
    [CorpusFact]
    public void FrontendDdmNormalsMatchNativeWriter()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample/Builds is not available");
        var folder = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)", "frontend");
        Assert.SkipWhen(!Directory.Exists(folder), "THPS2X frontend corpus is not available");
        foreach (var name in new[] { "bboombox", "earth", "mboombox", "sboombox", "xbcontrl" })
        {
            var file = DdmFile.Parse(File.ReadAllBytes(Path.Combine(folder, name + ".DDM")));
            var document = new ModelDocument { Name = name, SourceKind = ModelSourceKind.Ddm };
            foreach (var material in file.Objects.SelectMany(static item => item.Materials))
            {
                var normalized = new RenderMaterial { Name = material.Name };
                normalized.NativeMetadata.Add(new DdmBlendRenderMetadata(material.BlendMode, material.DrawOrder,
                    material.TextureName, material.DiffuseR, material.DiffuseG, material.DiffuseB, material.DiffuseA));
                document.Materials.Add(normalized);
            }
            DdmGeometryWriter.PopulateDdm(document, file, null);
            Assert.True(DdmNeutralSceneAdapter.TryAdapt(document, out _, out var reason, TestContext.Current.CancellationToken), name + ": " + reason);
            var (neutralBytes, neutralTriangles) = new GltfModelExporter().BuildGlbBytes(document);
            var (nativeBytes, nativeTriangles) = new GltfModelExporter().BuildGlbBytes(CopyWithSourceKind(document, ModelSourceKind.Generic));
            Assert.NotNull(neutralBytes);
            Assert.NotNull(nativeBytes);
            Assert.Equal(nativeTriangles, neutralTriangles);
            var actual = CornerNormals(ModelRoot.ParseGLB(neutralBytes));
            var expected = CornerNormals(ModelRoot.ParseGLB(nativeBytes));
            Assert.Equal(expected.Count, actual.Count);
            foreach (var (key, normals) in expected)
            {
                Assert.True(actual.TryGetValue(key, out var candidate), name + " lost a geometry/color/UV corner");
                Assert.Equal(normals.Count, candidate.Count);
                var sortedExpected = normals.OrderBy(static normal => normal.X).ThenBy(static normal => normal.Y).ThenBy(static normal => normal.Z);
                var sortedActual = candidate.OrderBy(static normal => normal.X).ThenBy(static normal => normal.Y).ThenBy(static normal => normal.Z);
                foreach (var (expectedNormal, actualNormal) in sortedExpected.Zip(sortedActual))
                {
                    Assert.InRange(Vector3.Distance(expectedNormal, actualNormal), 0, 0.00001f);
                }
            }
        }
    }

    /// <summary>Expands every encoded triangle corner while retaining exact position, color and UV identities.</summary>
    private static Dictionary<(Vector3 Position, Vector4 Color, Vector2 TexCoord), List<Vector3>> CornerNormals(ModelRoot model)
    {
        var result = new Dictionary<(Vector3, Vector4, Vector2), List<Vector3>>();
        foreach (var primitive in model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives))
        {
            var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
            var colors = primitive.GetVertexAccessor("COLOR_0").AsVector4Array();
            var coordinates = primitive.GetVertexAccessor("TEXCOORD_0").AsVector2Array();
            var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
            foreach (var index in primitive.GetIndices())
            {
                var key = (positions[(int)index], colors[(int)index], coordinates[(int)index]);
                if (!result.TryGetValue(key, out var values))
                {
                    values = [];
                    result.Add(key, values);
                }
                values.Add(normals[(int)index]);
            }
        }
        return result;
    }

    /// <summary>Preserves every DDM extension record without taking ownership of native source buffers.</summary>
    [Fact]
    public void AdaptationOwnsBuffersAndDoesNotMutateTheNativeDocument()
    {
        var source = Fixture();
        var originalVertex = source.Meshes[0].Primitives[0].Vertices[0];
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(source, out var scene, out _, TestContext.Current.CancellationToken));
        source.Meshes[0].Primitives[0].Vertices[0] = originalVertex with { Position = new Vector3(99) };
        source.Textures[0].PngBytes![0] = 0;
        Assert.Equal(originalVertex.Position, scene.Meshes[0].Primitives[0].Vertices[0].Position);
        Assert.Equal(137, scene.Images[0].CopyContent()[0]);
        Assert.Equal(2, source.Materials.Count);
        Assert.IsType<DdmBlendRenderMetadata>(Assert.Single(source.Materials[0].NativeMetadata));
        var graph = SceneGltfBuilder.Build(scene, GltfExportIntent.Interchange, TestContext.Current.CancellationToken);
        Assert.Equal(GltfExportIntent.Interchange, graph.Intent);
    }

    /// <summary>Animation and placed-level source kinds retain their native path, including cubic and skin semantics.</summary>
    [Theory]
    [InlineData("placed")]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("overbright")]
    public void UnsupportedNativeCapabilitiesAreExplicit(string capability)
    {
        var source = Fixture();
        if (capability == "placed")
        {
            source = CopyWithSourceKind(source, ModelSourceKind.DdmPlacedLevel);
        }
        if (capability == "animation")
        {
            source.Animations.Add(new ModelAnimation { Name = "cubic-native" });
        }
        if (capability == "skin")
        {
            source.Skeletons.Add(new ModelSkeleton { Name = "native-rig" });
        }
        if (capability == "overbright")
        {
            var primitive = source.Meshes[0].Primitives[0];
            primitive.Vertices[0] = primitive.Vertices[0] with { Color = new Vector4(2) };
        }
        Assert.False(DdmNeutralSceneAdapter.TryAdapt(source, out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Cancellation is checked before even an unsupported document can return success or fallback.</summary>
    [Fact]
    public void PreCancelledAdaptationCannotReturnAResult()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => DdmNeutralSceneAdapter.TryAdapt(
            new ModelDocument { Name = "empty" }, out _, out _, cancellation.Token));
    }

    /// <summary>Runs the existing DDM geometry and PNG preparation on an independently authored two-material source.</summary>
    private static ModelDocument Fixture()
    {
        var materials = new[] { Material("raw", 0), Material("additive", 1) };
        var file = new DdmFile
        {
            Objects = [new DdmObject
            {
                Name = "triangle", Materials = materials.ToList(),
                Vertices =
                [
                    new DdmVertex(0, 0, 0, 0, 0, 1, 255, 255, 255, 255, 0, 0),
                    new DdmVertex(1, 0, 0, 0, 0, 1, 255, 255, 255, 255, 1, 0),
                    new DdmVertex(0, 1, 0, 0, 0, 1, 255, 255, 255, 255, 0, 1)
                ],
                Indices = [0, 1, 2], Splits = [new DdmSplit(0, 0, 3), new DdmSplit(1, 0, 3)]
            }]
        };
        var document = new ModelDocument { Name = "ordinary", SourceKind = ModelSourceKind.Ddm };
        foreach (var material in materials)
        {
            var normalized = new RenderMaterial { Name = material.Name };
            normalized.NativeMetadata.Add(new DdmBlendRenderMetadata(material.BlendMode, material.DrawOrder,
                material.TextureName, material.DiffuseR, material.DiffuseG, material.DiffuseB, material.DiffuseA));
            document.Materials.Add(normalized);
        }
        DdmGeometryWriter.PopulateDdm(document, file, new Dictionary<string, byte[]> { ["shared"] = DdsPixel() });
        return document;
    }

    /// <summary>Authors one uncompressed RGBA DDS pixel for the native DDX texture-cache input contract.</summary>
    private static byte[] DdsPixel()
    {
        var bytes = new byte[132];
        ReadOnlySpan<uint> header =
        [
            0x20534444, 124, 0x100F, 1, 1, 4, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            32, 0x41, 0, 32, 0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000,
            0x1000, 0, 0, 0, 0
        ];
        for (var index = 0; index < header.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), header[index]);
        }
        bytes[128] = 64;
        bytes[129] = 128;
        bytes[130] = 192;
        bytes[131] = 255;
        return bytes;
    }

    /// <summary>Creates an explicit DDM material record with a pinned draw-order value.</summary>
    private static DdmMaterial Material(string name, uint blend) => new()
    {
        Name = name, TextureName = "shared", BlendMode = blend, DrawOrder = 37,
        DiffuseR = 255, DiffuseG = 255, DiffuseB = 255, DiffuseA = 255
    };

    /// <summary>Shares stable source objects with a comparison document while selecting the prior native writer.</summary>
    private static ModelDocument CopyWithSourceKind(ModelDocument source, ModelSourceKind kind)
    {
        var copy = new ModelDocument { Name = source.Name, SourceKind = kind, TriangleCount = source.TriangleCount, PreserveVertexNormals = source.PreserveVertexNormals };
        copy.Scenes.AddRange(source.Scenes);
        copy.Nodes.AddRange(source.Nodes);
        copy.Meshes.AddRange(source.Meshes);
        copy.Materials.AddRange(source.Materials);
        copy.Textures.AddRange(source.Textures);
        return copy;
    }
}
