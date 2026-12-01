// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises the authored DHJ writer's native composition, source gates and owned snapshot boundary.</summary>
public sealed class DhjLevelSceneAdapterTests(TestPaths paths)
{
    /// <summary>The verified extracted handset profile admits its tutorial with sky and refuses China's unrepresented effects.</summary>
    [CorpusFact]
    public void OriginalTutorialRetainsSkyAndChinaRequiresUnsupportedMaterialBehavior()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Game builds unavailable.");
        var install = Path.Combine(builds, "Tony Hawk's Downhill Jam (2007-10-14, J2ME - Final; 1.0.2)");
        var trackDirectory = Path.Combine(install, "Contents", "data", "3d");
        Assert.SkipWhen(!File.Exists(Path.Combine(trackDirectory, "tut.track"))
            || !File.Exists(Path.Combine(trackDirectory, "cn_01.track")), "Original DHJ handset scene data unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var catalog = DhjLevelCatalog.TryOpen(install, token);
        Assert.NotNull(catalog);
        var tutorial = catalog.Build("data/3d/tut.track", token);
        var identity = catalog.GetPhysicalSourcePath("data/3d/tut.track");
        Assert.True(DhjLevelSceneAdapter.TryAdapt(tutorial, identity, out var scene, out var reason, token), reason);
        Assert.Equal(identity, scene.SourceIdentity);
        Assert.NotEmpty(tutorial.Instances);
        Assert.NotEmpty(tutorial.Sky.Nodes);
        Assert.Equal(tutorial.Scene.TriangleCount + tutorial.Sky.TriangleCount,
            scene.Meshes.Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Count / 3)));
        Assert.Equal(tutorial.Scene.Textures.Count + tutorial.Sky.Textures.Count, scene.Images.Count);
        Assert.All(scene.Nodes.Take(tutorial.Scene.Nodes.Count), node => Assert.Null(node.Presentation));
        Assert.All(scene.Nodes.Skip(tutorial.Scene.Nodes.Count), node => Assert.True(node.Presentation?.IsSky));
        Assert.Equal(tutorial.Sky.Meshes.SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices)
                .Select(vertex => new SceneVertex(vertex.Position, vertex.Normal, vertex.Color, vertex.TexCoord)),
            scene.Meshes.Skip(tutorial.Scene.Meshes.Count).SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices));
        Assert.All(scene.Samplers, sampler => Assert.Equal(new SceneSampler(SceneTextureWrap.ClampToEdge,
            SceneTextureWrap.ClampToEdge, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest), sampler));

        var china = catalog.Build("data/3d/cn_01.track", token);
        Assert.False(DhjLevelSceneAdapter.TryAdapt(china, catalog.GetPhysicalSourcePath("data/3d/cn_01.track"),
            out var refused, out reason, token));
        Assert.Null(refused);
        Assert.Contains("material", reason, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(china.Sky.Meshes);
    }

    /// <summary>World placements retain exact coordinates while only the separately indexed sky follows the camera.</summary>
    [Fact]
    public void CombinesWorldAndSkyWithClockwiseSourceFronts()
    {
        var source = Fixture();
        Assert.True(DhjLevelSceneAdapter.TryAdapt(source, "archive/occurrence:7", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(DhjLevelSceneAdapter.SourceFormat, scene.SourceFormat);
        Assert.Equal("archive/occurrence:7", scene.SourceIdentity);
        Assert.Equal(source.Scene.Nodes.Count + source.Sky.Nodes.Count, scene.Nodes.Count);
        Assert.Equal(source.Scene.Meshes.Count + source.Sky.Meshes.Count, scene.Meshes.Count);
        Assert.Equal(source.Scene.Materials.Count + source.Sky.Materials.Count, scene.Materials.Count);
        Assert.Equal(source.Scene.Textures.Count + source.Sky.Textures.Count, scene.Images.Count);
        Assert.Equal(Enumerable.Range(0, scene.Nodes.Count), Assert.Single(scene.Scenes).RootNodeIndices);
        CheckDocument(source.Scene, 0, 0, 0, 0, false);
        CheckDocument(source.Sky, source.Scene.Nodes.Count, source.Scene.Meshes.Count,
            source.Scene.Materials.Count, source.Scene.Textures.Count, true);
        Assert.Equal(new Vector3(13, 5, 7), scene.Meshes[0].Primitives[0].Vertices[0].Position);
        Assert.Equal(new Vector3(4096, 10, 8192), scene.Meshes[1].Primitives[0].Vertices[0].Position);
        Assert.Equal(new Vector3(8, 22, 0), scene.Meshes[^1].Primitives[0].Vertices[3].Position);

        // Compare every copied domain against the independently prepared original side of the composition.
        void CheckDocument(ModelDocument original, int nodeOffset, int meshOffset, int materialOffset, int imageOffset, bool sky)
        {
            for (var index = 0; index < original.Nodes.Count; index++)
            {
                var node = scene.Nodes[index + nodeOffset];
                Assert.Equal(original.Nodes[index].Name, node.Name);
                Assert.Equal(original.Nodes[index].Transform, node.LocalTransform);
                Assert.Equal(original.Nodes[index].MeshIndex + meshOffset, node.MeshIndex);
                Assert.Equal(sky, node.Presentation?.IsSky == true);
            }
            for (var index = 0; index < original.Meshes.Count; index++)
            {
                var mesh = scene.Meshes[index + meshOffset];
                Assert.Equal(original.Meshes[index].Name, mesh.Name);
                Assert.Equal(original.Meshes[index].Primitives.Count, mesh.Primitives.Count);
                for (var draw = 0; draw < mesh.Primitives.Count; draw++)
                {
                    var expected = original.Meshes[index].Primitives[draw];
                    var actual = mesh.Primitives[draw];
                    Assert.Equal(expected.Name, actual.Name);
                    Assert.Equal(expected.MaterialIndex + materialOffset, actual.MaterialIndex);
                    Assert.Equal(expected.Indices.Chunk(3).SelectMany(triangle => new[] { triangle[0], triangle[2], triangle[1] }),
                        actual.Indices);
                    Assert.Equal(expected.HasGeneratedFaceNormals ? SceneNormalMode.Flat : SceneNormalMode.Vertex, actual.NormalMode);
                    Assert.Equal(expected.Vertices.Select(value => new SceneVertex(value.Position, value.Normal, value.Color, value.TexCoord)),
                        actual.Vertices);
                }
            }
            for (var index = 0; index < original.Materials.Count; index++)
            {
                var expected = original.Materials[index];
                var actual = scene.Materials[index + materialOffset];
                Assert.Equal(expected.Name, actual.Name);
                Assert.Equal(expected.BaseColor, actual.BaseColor);
                Assert.Equal(expected.DoubleSided, actual.DoubleSided);
                Assert.Equal(expected.Unlit, actual.Unlit);
                Assert.Equal(expected.AlphaCutoff, actual.AlphaCutoff);
                Assert.Equal(expected.AlphaMode == ModelAlphaMode.Mask ? SceneAlphaMode.Mask : SceneAlphaMode.Opaque, actual.AlphaMode);
                Assert.Equal(expected.TextureIndex + imageOffset, actual.Texture?.ImageIndex);
                Assert.Equal(expected.TextureIndex + imageOffset, actual.Texture?.SamplerIndex);
            }
            for (var index = 0; index < original.Textures.Count; index++)
            {
                Assert.Equal(original.Textures[index].Name, scene.Images[index + imageOffset].Name);
                Assert.Equal(original.Textures[index].PngBytes, scene.Images[index + imageOffset].CopyContent());
                Assert.Equal(new SceneSampler(SceneTextureWrap.ClampToEdge, SceneTextureWrap.ClampToEdge,
                    SceneTextureFilter.Nearest, SceneTextureFilter.Nearest), scene.Samplers[index + imageOffset]);
            }
        }
    }

    /// <summary>Mutable source geometry, image bytes and placement lists cannot alter an admitted snapshot.</summary>
    [Fact]
    public void OwnsCopiedVerticesIndicesImagesAndNodeLists()
    {
        var source = Fixture();
        Assert.True(DhjLevelSceneAdapter.TryAdapt(source, "fixture", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var vertex = scene.Meshes[0].Primitives[0].Vertices[0];
        var image = scene.Images[0].CopyContent();
        var firstIndex = scene.Meshes[0].Primitives[0].Indices[0];
        var original = source.Scene.Meshes[0].Primitives[0];
        original.Vertices[0] = original.Vertices[0] with { Position = new Vector3(999) };
        original.Indices[0] = 999;
        var sourceImage = Assert.IsType<byte[]>(source.Scene.Textures[0].PngBytes);
        sourceImage[0] ^= 255;
        source.Scene.Nodes.Clear();
        Assert.Equal(vertex, scene.Meshes[0].Primitives[0].Vertices[0]);
        Assert.Equal(firstIndex, scene.Meshes[0].Primitives[0].Indices[0]);
        Assert.Equal(image, scene.Images[0].CopyContent());
        Assert.Equal(4, scene.Nodes.Count);
    }

    /// <summary>Sky without source normals derives its displayed normals from the converted winding.</summary>
    [Fact]
    public void DerivesSkyFaceNormalsFromNativeWindingWhenSourceNormalsAreAbsent()
    {
        var resources = DhjSceneFixture.Resources();
        resources["data/3d/sky.mbac"] = MascotModelFixture.Build(normals: false);
        var source = DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "no sky normals", resources.GetValueOrDefault,
            TestContext.Current.CancellationToken);
        Assert.False(source.Sky.PreserveVertexNormals);
        Assert.True(DhjLevelSceneAdapter.TryAdapt(source, "fixture", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var sky = scene.Meshes[source.Scene.Meshes.Count].Primitives[0];
        Assert.Equal(SceneNormalMode.Flat, sky.NormalMode);
        Assert.Equal(new[] { 0, 2, 1 }, sky.Indices);
    }

    /// <summary>Ordinary half-alpha remains a blend surface rather than becoming opaque or additive.</summary>
    [Fact]
    public void PreservesAdmittedHalfAlphaAndPaletteKeyMaterials()
    {
        var source = Fixture();
        var polygon = source.Models[0].Data.Polygons[0];
        source.Models[0].Data.Polygons[0] = polygon with { Material = 2 };
        source.Scene.Materials[0].AlphaMode = ModelAlphaMode.Blend;
        source.Scene.Materials[0].BaseColor = new Vector4(1, 1, 1, .5f);
        Assert.True(DhjLevelSceneAdapter.TryAdapt(source, "fixture", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(SceneAlphaMode.Blend, scene.Materials[0].AlphaMode);
        Assert.Equal(.5f, scene.Materials[0].BaseColor.W);
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[1].AlphaMode);
    }

    /// <summary>Raw native effects cannot be admitted merely because their prepared export approximates ordinary alpha.</summary>
    /// <param name="flags">The unsupported original MBAC material flags.</param>
    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(32)]
    [InlineData(64)]
    public void RefusesUnrepresentedOriginalMaterialFlags(int flags)
    {
        var source = Fixture();
        var polygon = source.Models[0].Data.Polygons[0];
        source.Models[0].Data.Polygons[0] = polygon with { Material = flags };
        Assert.False(DhjLevelSceneAdapter.TryAdapt(source, "fixture", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("material", reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sampling changes and missing camera-relative role declarations require an explicit new capability.</summary>
    /// <param name="sampler">True changes sampling; false removes the authored sky role.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefusesChangedSamplerOrMissingSkyRole(bool sampler)
    {
        var source = Fixture();
        if (sampler)
        {
            var old = source.Scene.Textures[0];
            source.Scene.Textures[0] = new ModelTexture
            {
                Name = old.Name, PngBytes = old.PngBytes, WrapU = old.WrapU, WrapV = old.WrapV, NearestFilter = false
            };
        }
        else
        {
            source.Sky.Meshes[0].Primitives[0].NativeMetadata.Clear();
        }
        Assert.False(DhjLevelSceneAdapter.TryAdapt(source, "fixture", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.NotNull(reason);
    }

    /// <summary>Invalid local domains fail before composition could accidentally resolve them against the sky.</summary>
    /// <param name="domain">The invalid reference domain: image, mesh, child, material or root.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void DoesNotResolveInvalidWorldReferencesAgainstSkyDomains(int domain)
    {
        var source = Fixture();
        if (domain == 0)
        {
            source.Scene.Materials[0].TextureIndex = source.Scene.Textures.Count;
        }
        else if (domain == 1)
        {
            var node = source.Scene.Nodes[0];
            source.Scene.Nodes[0] = new ModelNode { Name = node.Name, MeshIndex = source.Scene.Meshes.Count };
        }
        else if (domain == 2)
        {
            source.Scene.Nodes[0].ChildNodeIndices.Add(source.Scene.Nodes.Count);
        }
        else if (domain == 3)
        {
            var primitive = source.Scene.Meshes[0].Primitives[0];
            source.Scene.Meshes[0].Primitives[0] = new ModelPrimitive
            {
                Name = primitive.Name, Vertices = primitive.Vertices, Indices = primitive.Indices,
                MaterialIndex = source.Scene.Materials.Count
            };
        }
        else
        {
            var definition = new ModelScene { Name = "invalid root" };
            definition.RootNodeIndices.Add(source.Scene.Nodes.Count);
            source.Scene.Scenes.Clear();
            source.Scene.Scenes.Add(definition);
        }
        Assert.Throws<InvalidDataException>(() => DhjLevelSceneAdapter.TryAdapt(source, "fixture", out _, out _,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Cancellation preserves the supplied token and never publishes a partially copied scene.</summary>
    [Fact]
    public void CanceledAdmissionPreservesToken()
    {
        var source = Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            DhjLevelSceneAdapter.TryAdapt(source, "fixture", out _, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    /// <summary>Builds two authored placements and an independently prepared static sky using the existing MBAC/MTRA fixture.</summary>
    /// <returns>A fresh prepared result whose mutable inputs are owned by the calling test.</returns>
    private static DhjSceneGeometryWriter.Result Fixture()
    {
        var resources = DhjSceneFixture.Resources();
        return DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "fixture", resources.GetValueOrDefault,
            TestContext.Current.CancellationToken);
    }
}
