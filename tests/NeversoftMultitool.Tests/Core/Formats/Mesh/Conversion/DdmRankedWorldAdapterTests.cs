using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Composition;
using Slfx77.Multitool.Core.Worlds;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks source-ordered DDM presentation through the production geometry writer and source-owning world adapter.</summary>
public sealed class DdmRankedWorldAdapterTests
{
    /// <summary>Texture indices do not reorder or split geometry, including sparse indices and an unused lower index.</summary>
    [Fact]
    public void TextureIndicesRetainPrimitiveOrderAndSourceSurfaceValues()
    {
        var token = TestContext.Current.CancellationToken;
        var original = RankedDocument(false, false);
        Assert.Single(original.Meshes);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(original, "ranked.ddm", out var scene,
            out var reason, token), reason);

        Assert.Equal(original.Nodes.Select(static node => node.Transform), scene.Nodes.Select(static node => node.LocalTransform));
        for (var meshIndex = 0; meshIndex < original.Meshes.Count; meshIndex++)
        {
            var sourceMesh = original.Meshes[meshIndex];
            var mesh = scene.Meshes[meshIndex];
            Assert.Equal(sourceMesh.Name, mesh.Name);
            Assert.Equal(sourceMesh.Primitives.Count, mesh.Primitives.Count);
            for (var primitiveIndex = 0; primitiveIndex < sourceMesh.Primitives.Count; primitiveIndex++)
            {
                var sourcePrimitive = sourceMesh.Primitives[primitiveIndex];
                var primitive = mesh.Primitives[primitiveIndex];
                Assert.Equal(sourcePrimitive.Name, primitive.Name);
                Assert.Equal(sourcePrimitive.Indices, primitive.Indices);
                Assert.Equal(sourcePrimitive.Vertices.Select(static vertex => vertex.Position),
                    primitive.Vertices.Select(static vertex => vertex.Position));
                var material = scene.Materials[primitive.MaterialIndex!.Value];
                var sourceMaterial = original.Materials[sourcePrimitive.MaterialIndex];
                Assert.Equal(sourceMaterial.BaseColor, material.BaseColor);
                Assert.Equal(sourceMaterial.DoubleSided, material.DoubleSided);
                Assert.Equal(sourceMaterial.Unlit, material.Unlit);
                Assert.Null(material.RenderState);
            }
        }
        Assert.Equal(37u, original.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>().Single().PsxTextureIndex);
        Assert.Equal(4_000_000_000u, original.Materials[1].NativeMetadata.OfType<DdmBlendRenderMetadata>().Single().PsxTextureIndex);
    }

    /// <summary>Flat object bounds never manufacture a draw rank or alter source geometry.</summary>
    /// <param name="flat">Whether the object has a small bounding-box extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlatBoundsNeverInventRenderOrdering(bool flat)
    {
        var original = RankedDocument(true, flat);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(original, "uniform.ddm", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var mesh = Assert.Single(scene.Meshes);
        foreach (var primitive in mesh.Primitives)
        {
            var material = scene.Materials[primitive.MaterialIndex!.Value];
            Assert.Null(material.RenderState);
        }
    }

    /// <summary>World content retains authored placements and child transforms without offsetting meshes or changing pick identities.</summary>
    [Fact]
    public async Task SourcePlacementsPreserveAuthoredHierarchyAndPresentedBounds()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Nested();
        var unranked = new ModelMesh { Name = "child geometry" };
        unranked.Primitives.Add(CopyPrimitive(original.Meshes[0].Primitives[0], "child"));
        original.Meshes.Add(unranked);
        var parent = original.Nodes[0];
        original.Nodes[0] = new ModelNode { Name = parent.Name, MeshIndex = 0, Transform = parent.Transform };
        original.Nodes[0].ChildNodeIndices.Add(1);
        var child = original.Nodes[1];
        original.Nodes[1] = new ModelNode { Name = child.Name, MeshIndex = 1, Transform = child.Transform };
        var owner = new DdmWorldTestOwner();
        Assert.True(DdmWorldDocumentSource.TryCreate(original, "nested.ddm", 9, owner, out var source,
            out var reason, sourceCancellation: token, cancellationToken: token), reason);
        await using var retained = source;
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(source.DefaultEntry, token));
        var instances = presentation.Document.Instances;
        Assert.Equal(2, instances.Count);
        Assert.Equal(parent.Transform, instances[0].Transform);
        Assert.Equal(child.Transform * parent.Transform, instances[1].Transform);
        var placements = new List<ModelScenePlacement>();
        foreach (var instance in instances)
        {
            var model = Assert.IsType<SharedModelDocument>(await source.LoadModelAsync(instance.ModelKey, token));
            Assert.True(source.TryGetNodeIndex(source.DefaultEntry, instance.Id, out var nodeIndex));
            Assert.Equal((ulong)nodeIndex + 1, instance.Id);
            Assert.Equal(Matrix4x4.Identity,
                Assert.Single(model.Nodes).LocalTransform);
            placements.Add(new ModelScenePlacement(instance.Id.ToString(CultureInfo.InvariantCulture), model, instance.Transform));
        }
        var composition = ModelSceneComposer.Compose("ranked world", placements, presentation.Document.Units,
            cancellationToken: token);
        var evaluator = ScenePoseEvaluator.CreateInSourceCoordinates(composition.Document, true, token);
        var pose = evaluator.CreateWorkspace(composition.Document.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var bounds = Assert.IsType<Slfx77.Multitool.Core.Presentation.Bounds3>(ScenePoseBounds.Measure(pose, token));
        Assert.Equal(bounds.Minimum, presentation.Document.Bounds.Minimum);
        Assert.Equal(bounds.Maximum, presentation.Document.Bounds.Maximum);
        var mapping = WorldSceneCompositionMap.Create(composition, instances.Select(static item => item.Id).ToArray(),
            instances.Select(static _ => true).ToArray(), token);
        var picker = new SceneTriangleInspectionProvider(source, 9, pose,
            new SceneTriangleInspectionLimits(16, 16, 32, 16), token);
        Assert.True(mapping.MatchesPickDomain(picker.Domain));
        Assert.Equal(2, picker.Domain.TargetCount);
        for (var index = 0; index < picker.NodeIndices.Count; index++)
        {
            Assert.True(mapping.TryGetPlacementOfPickOccurrence(index, out var placement));
            Assert.Equal(instances[placement].Id, mapping.GetElementId(placement));
            var instanceIndex = pose.Instances.ToList().FindIndex(item => item.NodeIndex == picker.NodeIndices[index]);
            Assert.True(instanceIndex >= 0);
            var point = pose.GetWorldPositions(instanceIndex).Span[0];
            var expectedTransform = placement == 0 ? parent.Transform
                : child.Transform * parent.Transform;
            var expected = Vector3.Transform(original.Meshes[placement].Primitives[0].Vertices[0].Position, expectedTransform);
            Assert.Equal(expected, point);
        }
        Assert.Equal(parent.Transform, source.Scene.Nodes[0].LocalTransform);
        Assert.Equal(child.Transform, source.Scene.Nodes[1].LocalTransform);
    }

    /// <summary>Legacy fabricated draw metadata remains refused rather than silently restoring the removed offset policy.</summary>
    [Fact]
    public void FabricatedMetadataIsRefusedByEveryDdmNativeRoute()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Placed();
        original.Meshes[0].Primitives[0].NativeMetadata.Add(new MeshDrawOrderMetadata(1, 1, 0, 0, 0, 0.1f));
        var ordinary = DdmWorldTestFixture.WithKind(original, ModelSourceKind.Ddm);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativePreview(ordinary, out _, out _, token));
        Assert.False(DdmNeutralSceneAdapter.TryAdapt(ordinary, out _, out _, token));
        original.Meshes[0].Primitives[0].NativeMetadata.Add(new PsxSkyRenderMetadata());
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(original, "ranked.ddm", out _, out var reason, token));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Any legacy ordering declaration is refused and never transfers source ownership, even with a later finite value.</summary>
    /// <param name="drawIndex">The first declaration's authored ordering priority.</param>
    /// <param name="passIndex">The first declaration's depth-bias rank.</param>
    /// <param name="x">The local X separation component.</param>
    /// <param name="y">The local Y separation component.</param>
    /// <param name="z">The local Z separation component.</param>
    [Theory]
    [InlineData(-1, 0, 0f, 0f, 0f)]
    [InlineData(0, -1, 0f, 0f, 0f)]
    [InlineData(0, 0, float.NaN, 0f, 0f)]
    [InlineData(0, 0, 0f, float.NaN, 0f)]
    [InlineData(0, 0, 0f, 0f, float.NaN)]
    [InlineData(0, 0, float.PositiveInfinity, 0f, 0f)]
    [InlineData(0, 0, 0f, float.NegativeInfinity, 0f)]
    [InlineData(0, 0, 0f, 0f, float.PositiveInfinity)]
    public async Task LegacyOrderingRetainsCallerOwnership(int drawIndex, int passIndex, float x, float y, float z)
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Placed();
        var metadata = original.Meshes[0].Primitives[0].NativeMetadata;
        metadata.Add(new MeshDrawOrderMetadata(drawIndex, passIndex, 0, x, y, z));
        metadata.Add(new MeshDrawOrderMetadata(1, 1, 0, 0, 0, 0.1f));
        await using var owner = new DdmWorldTestOwner();

        Assert.False(DdmWorldDocumentSource.TryCreate(original, "invalid-rank.ddm", 4, owner, out var source,
            out var reason, sourceCancellation: token, cancellationToken: token));
        Assert.Null(source);
        Assert.Contains("native primitive data", reason, StringComparison.Ordinal);
        Assert.Equal(0, owner.Attempts);
        Assert.False(owner.Released);
    }

    /// <summary>Even a zero-rank extension is fabricated DDM state and is not silently admitted.</summary>
    [Fact]
    public void ExplicitZeroRankIsNotAuthoredDdmState()
    {
        var original = DdmWorldTestFixture.Placed();
        original.Meshes[0].Primitives[0].NativeMetadata.Add(new MeshDrawOrderMetadata(0, 0, 0));
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(original, "zero-rank.ddm", out _,
            out _, TestContext.Current.CancellationToken));
    }

    /// <summary>Builds the actual geometry writer with sparse texture indices and an unused lower value.</summary>
    /// <param name="uniform">Whether both logical texture indices are equal.</param>
    /// <param name="flat">Whether source bounds are flat.</param>
    /// <returns>The actual placed geometry writer's source-ordered output.</returns>
    private static ModelDocument RankedDocument(bool uniform, bool flat)
    {
        var source = new DdmFile
        {
            Objects = [new DdmObject
            {
                Name = "ranked", BBoxExtentX = 2, BBoxExtentY = 2, BBoxExtentZ = flat ? 1 : 2,
                Materials = [Material(37), Material(uniform ? 37u : 4_000_000_000u), Material(0)],
                Vertices =
                [
                    new DdmVertex(0, 0, 0, 0, 0, 1, 255, 255, 255, 255, 0, 0),
                    new DdmVertex(2, 0, 0, 0, 0, 1, 255, 255, 255, 255, 1, 0),
                    new DdmVertex(0, 2, 0, 0, 0, 1, 255, 255, 255, 255, 0, 1)
                ],
                Indices = [0, 1, 2, 0, 1, 2], Splits = [new DdmSplit(0, 0, 3), new DdmSplit(1, 3, 3)]
            }]
        };
        var document = new ModelDocument { Name = "ranked", SourceKind = ModelSourceKind.DdmPlacedLevel };
        DdmGeometryWriter.PopulateDdmPlacedLevel(document, source, null, null, null, null);
        return document;
    }

    /// <summary>Creates an untextured source material with one explicit companion texture index.</summary>
    /// <param name="priority">The exact original material value.</param>
    /// <returns>A DDM material without external image dependencies.</returns>
    private static DdmMaterial Material(uint priority) => new()
    {
        Name = $"material {priority}", TextureName = "No_Texture_Map", PsxTextureIndex = priority,
        DiffuseR = 127, DiffuseG = 63, DiffuseB = 31, DiffuseA = 255
    };

    /// <summary>Copies source triangle data while deliberately omitting all source render metadata.</summary>
    /// <param name="source">The original primitive whose immutable values remain unchanged.</param>
    /// <param name="name">A distinct source primitive label.</param>
    /// <returns>A new primitive over the same authored arrays with no presentation extension.</returns>
    private static ModelPrimitive CopyPrimitive(ModelPrimitive source, string name) => new()
    {
        Name = name, MaterialIndex = source.MaterialIndex, Vertices = source.Vertices, Indices = source.Indices
    };

}
