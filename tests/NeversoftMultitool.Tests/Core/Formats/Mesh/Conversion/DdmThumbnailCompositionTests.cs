using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Core.Worlds;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that placed-DDM captures use the interactive world's geometry, offsets and source lifetime.</summary>
public sealed class DdmThumbnailCompositionTests
{
    /// <summary>Headless PNG planning frames both authored placements without inventing units or changing source geometry.</summary>
    [Fact]
    public async Task PlacedWorldWithUnknownUnitsFramesEveryAuthoredInstance()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Placed();
        var primitive = original.Meshes[0].Primitives[0];
        var expectedPoints = original.Nodes
            .SelectMany(node => primitive.Vertices.Select(vertex => Vector3.Transform(vertex.Position, node.Transform)))
            .ToArray();
        var owner = new DdmWorldTestOwner();
        await using var source = Create(original, owner, token);
        var composed = await source.ComposeDefaultSceneAsync(token);
        Assert.Same(SceneUnits.Unknown, composed.Units);
        var evaluator = ScenePoseEvaluator.CreateInSourceCoordinates(composed, true, token);
        var pose = evaluator.CreateWorkspace(composed.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, cancellationToken: token);
        presentation.Update(pose, null, token);

        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 512, -90, 0, token);

        Assert.NotNull(plan);
        Assert.Equal(2, pose.Instances.Count);
        Assert.Equal(512, Math.Max(plan.Width, plan.Height));
        foreach (var point in expectedPoints)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), plan.Camera.ViewProjection);
            Assert.InRange(clip.X / clip.W, -1.00001f, 1.00001f);
            Assert.InRange(clip.Y / clip.W, -1.00001f, 1.00001f);
            Assert.InRange(clip.Z / clip.W, 0, 1);
        }
        var center = (expectedPoints.Aggregate(Vector3.Min) + expectedPoints.Aggregate(Vector3.Max)) / 2;
        var projectedCenter = Vector4.Transform(new Vector4(center, 1), plan.Camera.ViewProjection);
        Assert.InRange(Math.Abs(projectedCenter.X / projectedCenter.W), 0, 0.00001f);
        Assert.InRange(Math.Abs(projectedCenter.Y / projectedCenter.W), 0, 0.00001f);
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>Ranked repeated meshes retain their offset before authored rotation, placement and source coordinates.</summary>
    [Fact]
    public async Task DefaultCaptureMatchesWorldBoundsAndSharesRepeatedGeometry()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Nested();
        var parent = original.Nodes[0];
        var secondTransform = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(-5, 2, 1);
        original.Nodes.Add(new ModelNode { Name = "repeated", MeshIndex = 0, Transform = secondTransform });
        parent.ChildNodeIndices.Add(3);
        var offset = new Vector3(0.25f, -0.5f, 0.75f);
        var primitive = original.Meshes[0].Primitives[0];
        primitive.NativeMetadata.Add(new MeshDrawOrderMetadata(3, 3, 0, offset.X, offset.Y, offset.Z));
        var originalTransforms = original.Nodes.Select(static node => node.Transform).ToArray();
        var originalVertices = primitive.Vertices.ToArray();
        var owner = new DdmWorldTestOwner();
        await using var source = Create(original, owner, token);
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(source.DefaultEntry, token));

        var composed = await source.ComposeDefaultSceneAsync(token);

        Assert.Equal("thumbnail.ddm", composed.SourceIdentity);
        Assert.Equal(source.Scene.SourceBasis, composed.SourceBasis);
        Assert.Same(presentation.Document.Units, composed.Units);
        var mesh = Assert.Single(composed.Meshes);
        var capturedPrimitive = Assert.Single(mesh.Primitives);
        var retainedPrimitive = source.Scene.Meshes[0].Primitives[0];
        Assert.Same(retainedPrimitive.Vertices, capturedPrimitive.Vertices);
        Assert.Same(retainedPrimitive.Indices, capturedPrimitive.Indices);
        var renderState = Assert.IsType<SceneRenderState>(composed.Materials[capturedPrimitive.MaterialIndex!.Value].RenderState);
        Assert.Equal(3, renderState.DrawOrder!.Priority);
        var depth = Assert.IsType<SceneViewDepthOffset>(renderState.ViewDepthOffset);
        Assert.Equal(1 - 3 * 0.0002, depth.PerspectiveScale);
        Assert.Equal(-3 * 0.0002, depth.PerspectiveOffset);
        var evaluator = ScenePoseEvaluator.CreateInSourceCoordinates(composed, true, token);
        var pose = evaluator.CreateWorkspace(composed.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        Assert.Equal(2, pose.Instances.Count);
        Assert.Equal(pose.Instances[0].MeshIndex, pose.Instances[1].MeshIndex);
        var bounds = Assert.IsType<Bounds3>(ScenePoseBounds.Measure(pose, token));
        AssertVector(presentation.Document.Bounds.Minimum, bounds.Minimum);
        AssertVector(presentation.Document.Bounds.Maximum, bounds.Maximum);

        var firstTransform = Matrix4x4.CreateTranslation(offset) * original.Nodes[1].Transform * parent.Transform;
        var repeatedTransform = Matrix4x4.CreateTranslation(offset) * secondTransform * parent.Transform;
        var expectedPoints = originalVertices.Select(static vertex => vertex.Position)
            .SelectMany(point => new[] { Vector3.Transform(point, firstTransform), Vector3.Transform(point, repeatedTransform) })
            .ToArray();
        AssertVector(expectedPoints.Aggregate(Vector3.Min), bounds.Minimum);
        AssertVector(expectedPoints.Aggregate(Vector3.Max), bounds.Maximum);
        Assert.Equal(originalTransforms, original.Nodes.Select(static node => node.Transform));
        Assert.Equal(originalTransforms, source.Scene.Nodes.Select(static node => node.LocalTransform));
        Assert.Equal(originalVertices, primitive.Vertices);
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>Canceling a thumbnail request preserves exact cancellation identity and permits a later current request.</summary>
    [Fact]
    public async Task RequestCancellationRetainsInputAndLaterCaptureAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = new DdmWorldTestOwner();
        await using var source = Create(DdmWorldTestFixture.Placed(), owner, token);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await source.ComposeDefaultSceneAsync(canceled.Token));

        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(0, owner.Attempts);
        Assert.NotNull(await source.ComposeDefaultSceneAsync(token));
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>Source replacement refuses stale capture without releasing its input; retirement closes admission permanently.</summary>
    [Fact]
    public async Task SourceCancellationAndRetirementRejectCapture()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = new DdmWorldTestOwner();
        using var replacement = new CancellationTokenSource();
        await using var source = Create(DdmWorldTestFixture.Placed(), owner, replacement.Token);
        await replacement.CancelAsync();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await source.ComposeDefaultSceneAsync(token));

        Assert.Equal(replacement.Token, error.CancellationToken);
        Assert.Equal(0, owner.Attempts);
        await source.DisposeAsync();
        Assert.Equal(1, owner.Attempts);
        Assert.True(owner.Released);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.ComposeDefaultSceneAsync(token));
    }

    /// <summary>Creates one retained, fully admitted placed-DDM source from independent synthetic source geometry.</summary>
    /// <param name="original">The authored parser document.</param>
    /// <param name="owner">The input lifetime observed by the test.</param>
    /// <param name="sourceCancellation">The source generation's retirement token.</param>
    /// <returns>The adapter retaining the original ownership and immutable copied geometry.</returns>
    private static DdmWorldDocumentSource Create(NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument original,
        IAsyncDisposable owner, CancellationToken sourceCancellation)
    {
        Assert.True(DdmWorldDocumentSource.TryCreate(original, "thumbnail.ddm", 31, owner, out var source,
            out var reason, sourceCancellation, TestContext.Current.CancellationToken), reason);
        return source;
    }

    /// <summary>Allows only single-precision matrix-product roundoff in independently composed source coordinates.</summary>
    /// <param name="expected">The independently evaluated coordinate.</param>
    /// <param name="actual">The world or capture coordinate.</param>
    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, 0.00001f);
    }
}
