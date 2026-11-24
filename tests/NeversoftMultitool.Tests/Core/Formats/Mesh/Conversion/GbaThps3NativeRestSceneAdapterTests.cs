using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks complete prepared THPS3 rest projections without a ROM, interchange file or rendering backend.</summary>
/// <remarks>The literal page and corner fixture exercises ownership and admission, not parser or engine fidelity.</remarks>
public sealed class GbaThps3NativeRestSceneAdapterTests
{
    /// <summary>Independent corner values never supplied to the mutable source fixture.</summary>
    private static readonly SceneVertex[] ExpectedVertices =
    [
        new(new Vector3(.25f, -.5f, .75f), Vector3.UnitZ, new Vector4(.25f, .5f, .75f, 1), new Vector2(.125f, .25f)),
        new(new Vector3(1.25f, -.5f, .75f), Vector3.UnitY, new Vector4(.5f, .75f, .25f, 1), new Vector2(.875f, .25f)),
        new(new Vector3(.25f, .5f, .75f), Vector3.UnitX, new Vector4(.75f, .25f, .5f, 1), new Vector2(.125f, .75f))
    ];

    /// <summary>Independent authored triangle order retained after the original index buffer changes.</summary>
    private static readonly int[] ExpectedIndices = [2, 0, 1];

    /// <summary>Retains every static declaration and owns all page, vertex, index and material values independently.</summary>
    /// <param name="nearest">Either declared sampler filter, including the existing automatic default.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompletePreparedRestSceneRetainsFieldsAndIndependentOwnership(bool nearest)
    {
        var document = CreateDocument(nearest);
        const string identity = "riders.pre::models/00_rider.chr.gba#occurrence=3";

        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, identity,
            out var scene, out var reason, TestContext.Current.CancellationToken, inspectionLightDirection: Vector3.UnitZ), reason);

        Assert.NotNull(scene);
        Assert.Null(reason);
        Assert.Equal(identity, scene.SourceIdentity);
        Assert.Equal(document.Name, scene.Name);
        Assert.Equal(document.Scenes[0].Name, Assert.Single(scene.Scenes).Name);
        var node = Assert.Single(scene.Nodes);
        Assert.Equal(document.Nodes[0].Name, node.Name);
        Assert.Equal(document.Nodes[0].Transform, node.LocalTransform);
        Assert.Equal(0, node.MeshIndex);
        Assert.Empty(scene.Animations);
        var image = Assert.Single(scene.Images);
        Assert.Equal("rider_page", image.Name);
        Assert.Equal(document.Textures[0].PngBytes, image.LegacyContent.ToArray());
        var originalPng = image.LegacyContent.ToArray();
        var sampler = Assert.Single(scene.Samplers);
        Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapU);
        Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapV);
        var expectedFilter = nearest ? SceneTextureFilter.Nearest : SceneTextureFilter.Automatic;
        Assert.Equal(expectedFilter, sampler.MinFilter);
        Assert.Equal(expectedFilter, sampler.MagFilter);
        Assert.Equal(2, scene.Materials.Count);
        var mesh = Assert.Single(scene.Meshes);
        Assert.Equal(document.Meshes[0].Name, mesh.Name);
        Assert.Equal(2, mesh.Primitives.Count);
        for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
        {
            var original = document.Meshes[0].Primitives[primitiveIndex];
            var actual = mesh.Primitives[primitiveIndex];
            Assert.Equal(original.Name, actual.Name);
            Assert.Equal(original.MaterialIndex, actual.MaterialIndex);
            Assert.Equal(ExpectedIndices, actual.Indices);
            Assert.Equal(original.Vertices.Length, actual.Vertices.Count);
            Assert.Empty(actual.MorphTargets);
            for (var corner = 0; corner < original.Vertices.Length; corner++)
            {
                Assert.Equal(original.Vertices[corner].Position, actual.Vertices[corner].Position);
                Assert.Equal(original.Vertices[corner].Normal, actual.Vertices[corner].Normal);
                Assert.Equal(original.Vertices[corner].Color, actual.Vertices[corner].Color);
                Assert.Equal(original.Vertices[corner].TexCoord, actual.Vertices[corner].TexCoord);
            }
        }
        for (var materialIndex = 0; materialIndex < scene.Materials.Count; materialIndex++)
        {
            var original = document.Materials[materialIndex];
            var actual = scene.Materials[materialIndex];
            Assert.Equal(original.Name, actual.Name);
            Assert.Equal(original.BaseColor, actual.BaseColor);
            Assert.Equal(original.AlphaCutoff, actual.AlphaCutoff);
            Assert.Equal(original.DoubleSided, actual.DoubleSided);
            Assert.True(actual.Unlit);
            Assert.Equal(SceneAlphaMode.Opaque, actual.AlphaMode);
            Assert.Equal(new SceneTextureBinding(0, 0), actual.Texture);
        }
        Assert.NotNull(scene.ExtrasJson);
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        Assert.Equal("thps3-rider", extras.RootElement.GetProperty("neversoftGbaSourceFamily").GetString());
        Assert.Equal("Retains parser rest geometry; no engine idle or actor portrait is inferred.",
            extras.RootElement.GetProperty("neversoftGbaPosePolicy").GetString());
        Assert.False(extras.RootElement.TryGetProperty("neversoftGbaClipIndex", out _));
        Assert.False(extras.RootElement.TryGetProperty("neversoftGbaCharacterIndex", out _));
        Assert.False(extras.RootElement.TryGetProperty("neversoftGbaOutfit", out _));

        document.Textures[0].PngBytes![0] = 0;
        document.Materials[0].BaseColor = Vector4.Zero;
        document.Materials[0].TextureIndex = null;
        document.Materials[0].AlphaCutoff = 1;
        document.Materials[0].DoubleSided = false;
        document.Materials[0].Unlit = false;
        document.Meshes[0].Primitives[0].Vertices[0] = new ModelVertex(new Vector3(99), -Vector3.UnitZ,
            Vector4.Zero, Vector2.One);
        document.Meshes[0].Primitives[0].Indices[0] = 1;
        document.Scenes[0].RootNodeIndices[0] = 99;
        document.Nodes[0].ChildNodeIndices.Add(99);
        document.Materials.Clear();
        document.Textures.Clear();
        document.Meshes.Clear();
        document.Nodes.Clear();
        document.Scenes.Clear();

        Assert.Equal(originalPng, image.LegacyContent.ToArray());
        Assert.Equal(Vector4.One, scene.Materials[0].BaseColor);
        Assert.Equal(.375f, scene.Materials[0].AlphaCutoff);
        Assert.True(scene.Materials[0].DoubleSided);
        Assert.True(scene.Materials[0].Unlit);
        Assert.Equal(new SceneTextureBinding(0, 0), scene.Materials[0].Texture);
        Assert.Equal(ExpectedIndices, mesh.Primitives[0].Indices);
        Assert.Equal(ExpectedVertices, mesh.Primitives[0].Vertices);
        Assert.Equal(0, Assert.Single(scene.Scenes[0].RootNodeIndices));
        Assert.Empty(node.Children);
        Assert.Single(scene.Nodes);
        Assert.Single(scene.Scenes);
        Assert.Single(scene.Meshes);
        Assert.Single(scene.Images);
        Assert.Equal(2, scene.Materials.Count);
        Assert.Empty(scene.Animations);
    }

    /// <summary>Refuses declared behavior that a complete static prepared-page projection cannot preserve.</summary>
    /// <param name="defect">One independently unsupported declaration added to an otherwise complete rider.</param>
    [Theory]
    [InlineData("source-family")]
    [InlineData("animation")]
    [InlineData("residual-morph")]
    [InlineData("skin")]
    [InlineData("camera")]
    [InlineData("native-metadata")]
    [InlineData("visibility")]
    [InlineData("psx-attribution")]
    [InlineData("missing-page")]
    [InlineData("unbound-material")]
    [InlineData("nonclamp-sampler")]
    [InlineData("lit-material")]
    [InlineData("blend-material")]
    public void UnsupportedRestDeclarationNeverPublishesPartialScene(string defect)
    {
        var document = CreateDocument(false, defect);

        Assert.False(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "fixture::rider#rest",
            out var scene, out var reason, TestContext.Current.CancellationToken));

        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(2, document.Meshes[0].Primitives.Count);
        Assert.Equal(2, document.Materials.Count);
    }

    /// <summary>An already canceled request throws before publishing or modifying its complete original scene.</summary>
    [Fact]
    public void PreCanceledRestRequestLeavesOriginalDocumentUnchanged()
    {
        var document = CreateDocument(false);
        var originalPng = document.Textures[0].PngBytes!.ToArray();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
        {
            GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "fixture::rider#rest",
                out _, out _, cancellation.Token);
        });

        Assert.Equal(originalPng, document.Textures[0].PngBytes);
        Assert.Equal(ExpectedIndices, document.Meshes[0].Primitives[0].Indices);
        Assert.Single(document.Meshes);
        Assert.Empty(document.Animations);
    }

    /// <summary>Cancellation raised while admitting an empty target declaration cannot publish a partial rest scene.</summary>
    [Fact]
    public void CancellationDuringRestAdmissionNeverPublishesScene()
    {
        var document = CreateDocument(false);
        var original = document.Meshes[0].Primitives[0];
        using var cancellation = new CancellationTokenSource();
        document.Meshes[0].Primitives[0] = new ModelPrimitive
        {
            Name = original.Name,
            MaterialIndex = original.MaterialIndex,
            Vertices = original.Vertices,
            Indices = original.Indices,
            MorphTargets = new CancelingEmptyTargets(cancellation)
        };
        Slfx77.Multitool.Core.Models.ModelDocument? scene = null;

        Assert.Throws<OperationCanceledException>(() =>
        {
            GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "fixture::rider#rest",
                out scene, out _, cancellation.Token);
        });

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Null(scene);
        Assert.Equal(ExpectedIndices, document.Meshes[0].Primitives[0].Indices);
        Assert.Single(document.Textures);
        Assert.Empty(document.Animations);
    }

    /// <summary>Builds the writer's static prepared-page shape from literal corner data and a real encoded 64-by-64 PNG.</summary>
    /// <param name="nearest">The original texture filter declaration to retain.</param>
    /// <param name="defect">An optional unsupported declaration for a refusal row.</param>
    /// <returns>A bounded single-scene, single-node, single-mesh THPS3 rest document with two materials.</returns>
    private static ModelDocument CreateDocument(bool nearest, string defect = "")
    {
        ModelNativeSource native = defect == "source-family"
            ? new GbaThps4RiderNativeSource([], [])
            : new GbaThps3RiderNativeSource([], []);
        var document = ModelDocument.CreateNative("00_rider", ModelSourceKind.GbaModel, native, triangleCount: 2);
        document.Scenes.Add(new ModelScene { Name = "scene", RootNodeIndices = { 0 } });
        document.Nodes.Add(new ModelNode
        {
            Name = "rider",
            MeshIndex = 0,
            Transform = Matrix4x4.CreateTranslation(2, 3, 4)
        });
        var rgba = new byte[GbaRiderPage.Size * GbaRiderPage.Size * 4];
        rgba[0] = 31;
        rgba[1] = 63;
        rgba[2] = 127;
        rgba[3] = 255;
        document.Textures.Add(new ModelTexture
        {
            Name = "rider_page",
            PngBytes = ImageWriter.WritePngToMemory(GbaRiderPage.Size, GbaRiderPage.Size, rgba),
            WrapU = defect == "nonclamp-sampler" ? ModelTextureWrap.Repeat : ModelTextureWrap.ClampToEdge,
            WrapV = ModelTextureWrap.ClampToEdge,
            NearestFilter = nearest
        });
        var mesh = new ModelMesh { Name = "rider" };
        for (var material = 0; material < 2; material++)
        {
            document.Materials.Add(new RenderMaterial
            {
                Name = "rider_m" + material,
                TextureIndex = 0,
                BaseColor = material == 0 ? Vector4.One : new Vector4(.75f, .5f, .25f, 1),
                AlphaCutoff = .375f,
                DoubleSided = material == 0
            });
            mesh.Primitives.Add(CreatePrimitive(material, defect));
        }
        document.Meshes.Add(mesh);
        switch (defect)
        {
            case "animation":
                document.Animations.Add(new ModelAnimation { Name = "declared_clip" });
                break;
            case "camera":
                document.PerspectiveCameras.Add(new ModelPerspectiveCamera
                {
                    Name = "declared_camera",
                    SkeletonIndex = 0,
                    BoneIndex = 0,
                    VerticalFieldOfViewRadians = 1,
                    ZNear = .1f,
                    ZFar = 10
                });
                break;
            case "native-metadata":
                mesh.Primitives[0].NativeMetadata.Add(new FixtureNativeMetadata());
                break;
            case "visibility":
                document.VisibilityGroups.Add(new ModelVisibilityGroup
                {
                    Id = "source-choice",
                    Label = "Source choice",
                    DefaultEnabled = true,
                    IsEnabled = true,
                    Source = default,
                    SourceReference = "fixture"
                });
                break;
            case "psx-attribution":
                mesh.Primitives[0].Vertices[0] = mesh.Primitives[0].Vertices[0] with { PsxDynamicLighting = false };
                break;
            case "missing-page":
                document.Textures.Clear();
                break;
            case "unbound-material":
                document.Materials[1].TextureIndex = null;
                break;
            case "lit-material":
                document.Materials[0].Unlit = false;
                break;
            case "blend-material":
                document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
                break;
        }
        return document;
    }

    /// <summary>Creates distinct static corner domains while preserving a deliberately nontrivial source triangle order.</summary>
    /// <param name="material">The original material ordinal and separate primitive position offset.</param>
    /// <param name="defect">An optional residual morph or skin declaration that must prevent static adaptation.</param>
    /// <returns>One owned source triangle with no animation domains unless the refusal row explicitly adds one.</returns>
    private static ModelPrimitive CreatePrimitive(int material, string defect)
    {
        var offset = new Vector3(material * 4, 0, 0);
        return new ModelPrimitive
        {
            Name = "m" + material,
            MaterialIndex = material,
            Vertices =
            [
                new(offset + new Vector3(.25f, -.5f, .75f), Vector3.UnitZ, new Vector4(.25f, .5f, .75f, 1), new Vector2(.125f, .25f)),
                new(offset + new Vector3(1.25f, -.5f, .75f), Vector3.UnitY, new Vector4(.5f, .75f, .25f, 1), new Vector2(.875f, .25f)),
                new(offset + new Vector3(.25f, .5f, .75f), Vector3.UnitX, new Vector4(.75f, .25f, .5f, 1), new Vector2(.125f, .75f))
            ],
            Indices = [2, 0, 1],
            Skin = material == 0 && defect == "skin"
                ? new ModelSkinBinding { SkeletonIndex = 0, Influences = [] } : null,
            MorphTargets = material == 0 && defect == "residual-morph"
                ? [new ModelMorphTarget { Name = "residual_pose", PositionDeltas = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY] }]
                : null
        };
    }

    /// <summary>Cancels exactly when admission inspects the declared target count, without a timer or worker race.</summary>
    /// <param name="cancellation">The synthetic request canceled after the adapter's initial entry check.</param>
    private sealed class CancelingEmptyTargets(CancellationTokenSource cancellation) : IReadOnlyList<ModelMorphTarget>
    {
        /// <summary>Signals mid-admission cancellation while retaining a valid empty target domain.</summary>
        public int Count
        {
            get
            {
                cancellation.Cancel();
                return 0;
            }
        }

        /// <summary>An empty target declaration has no addressable source target.</summary>
        /// <param name="index">Any index is outside this empty domain.</param>
        public ModelMorphTarget this[int index] => throw new ArgumentOutOfRangeException(nameof(index));

        /// <summary>Enumerates no targets if a consumer snapshots the valid empty declaration.</summary>
        /// <returns>An empty target enumerator.</returns>
        public IEnumerator<ModelMorphTarget> GetEnumerator()
        {
            return Enumerable.Empty<ModelMorphTarget>().GetEnumerator();
        }

        /// <summary>Enumerates the same empty target domain through the nongeneric collection contract.</summary>
        /// <returns>An empty target enumerator.</returns>
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    /// <summary>A source rendering declaration with no corresponding portable static behavior.</summary>
    private sealed record FixtureNativeMetadata() : NativeRenderMetadata("fixture-native-rendering");
}
