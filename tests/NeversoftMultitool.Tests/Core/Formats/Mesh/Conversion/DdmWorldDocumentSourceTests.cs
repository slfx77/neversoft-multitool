using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Composition;
using Slfx77.Multitool.Core.Worlds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks placed DDM geometry, exact world entry authority and retained source retirement.</summary>
public sealed class DdmWorldDocumentSourceTests
{
    /// <summary>Two identical labels retain one geometry payload and separate placed inspection identities.</summary>
    [Fact]
    public async Task RepeatedPlacementsRetainTransformsSharedGeometryAndDistinctPickIdentities()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Placed();
        var before = original.Meshes[0].Primitives[0].Vertices.ToArray();
        var owner = new DdmWorldTestOwner();
        await using var source = Create(original, owner, sourceCancellation: token);
        var catalog = await source.LoadCatalogAsync(token);
        var entry = Assert.Single(catalog.Entries);
        Assert.Same(entry, source.DefaultEntry);
        Assert.False(entry.HasMap2D);
        Assert.True(entry.HasScene3D);
        Assert.Null(await source.LoadMapAsync(entry, token));
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(entry, token));
        Assert.Same(source, presentation.Document.Content);
        Assert.Equal(SceneValueProvenance.Unknown, presentation.Document.Units.Provenance);
        Assert.Equal(1d, presentation.Document.Units.MetersPerUnit);
        var instances = presentation.Document.Instances;
        Assert.Equal(2, instances.Count);
        Assert.NotEqual(instances[0].Id, instances[1].Id);
        Assert.Equal(instances[0].ModelKey, instances[1].ModelKey);
        Assert.Equal(new Vector3(-1, -2, 3), instances[0].Transform.Translation);
        Assert.Equal(new Vector3(4, -5, -6), instances[1].Transform.Translation);
        Assert.Equal(original.Nodes[0].Name, original.Nodes[1].Name);
        Assert.Equal(original.Nodes[0].Transform, instances[0].Transform);
        Assert.Equal(original.Nodes[1].Transform, instances[1].Transform);

        var model = Assert.IsType<Slfx77.Multitool.Core.Models.ModelDocument>(
            await source.LoadModelAsync(instances[0].ModelKey, token));
        Assert.Same(model, await source.LoadModelAsync(instances[1].ModelKey, token));
        Assert.Same(source.Scene.Meshes[0], Assert.Single(model.Meshes));
        Assert.Same(source.Scene.Materials[0], Assert.Single(model.Materials));
        Assert.Equal(Matrix4x4.Identity, Assert.Single(model.Nodes).LocalTransform);
        Assert.Equal(before, original.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(0, owner.Attempts);

        var placements = instances.Select(instance => new ModelScenePlacement(
            instance.Id.ToString(CultureInfo.InvariantCulture), model, instance.Transform)).ToArray();
        var composition = ModelSceneComposer.Compose("placed", placements, presentation.Document.Units, cancellationToken: token);
        var map = WorldSceneCompositionMap.Create(composition,
            instances.Select(static instance => instance.Id).ToArray(), [true, true], token);
        var evaluator = ScenePoseEvaluator.CreateInSourceCoordinates(composition.Document, token);
        var pose = evaluator.CreateWorkspace(composition.Document.DefaultSceneIndex, token);
        var picker = new SceneTriangleInspectionProvider(source, source.CurrentGeneration, pose,
            new SceneTriangleInspectionLimits(8, 8, 16, 8), token);
        Assert.True(map.MatchesPickDomain(picker.Domain));
        Assert.Equal(2, picker.Domain.TargetCount);
        for (var occurrence = 0; occurrence < 2; occurrence++)
        {
            Assert.True(map.TryGetPlacementOfPickOccurrence(occurrence, out var placement));
            Assert.Equal(instances[occurrence].Id, map.GetElementId(placement));
            Assert.True(map.TryGetPlacementOfNode(picker.NodeIndices[occurrence], out var byNode));
            Assert.Equal(placement, byNode);
            Assert.True(source.TryGetNodeIndex(entry, instances[occurrence].Id, out var originalNode));
            Assert.Equal(occurrence, originalNode);
            var details = Assert.IsType<Slfx77.Multitool.Core.Maps.MapInspectionDetails>(
                presentation.DescribeElement!(instances[occurrence].Id));
            Assert.Equal(original.Nodes[occurrence].Name, details.DisplayName);
            Assert.Contains(details.Properties, static property => property.Key == "Source" && property.Value == "original.ddm");
            Assert.Contains(details.Properties, property => property.Key == "Node index" &&
                property.Value == occurrence.ToString(CultureInfo.InvariantCulture));
        }
        Assert.NotEqual(new InspectionTarget(picker.Domain, 0), new InspectionTarget(picker.Domain, 1));
    }

    /// <summary>Alternate scenes preserve their roots and compose child-to-parent matrices once, without baking geometry.</summary>
    [Fact]
    public async Task SceneSelectionPreservesParentTransformOrderAndUnselectedRoots()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Nested();
        await using var source = Create(original, new DdmWorldTestOwner(), sourceCancellation: token);
        var catalog = await source.LoadCatalogAsync(token);
        Assert.Equal(2, catalog.Entries.Count);
        Assert.Equal(catalog.Entries[0].Label, catalog.Entries[1].Label);
        Assert.NotEqual(catalog.Entries[0].Id, catalog.Entries[1].Id);
        var first = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(catalog.Entries[0], token));
        var second = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(catalog.Entries[1], token));
        var nested = Assert.Single(first.Document.Instances);
        var separate = Assert.Single(second.Document.Instances);
        Assert.Equal(original.Nodes[1].Transform * original.Nodes[0].Transform, nested.Transform);
        Assert.Equal(original.Nodes[2].Transform, separate.Transform);
        Assert.Equal(2ul, nested.Id);
        Assert.Equal(3ul, separate.Id);
        Assert.Equal(nested.ModelKey, separate.ModelKey);
        Assert.Same(await source.LoadModelAsync(nested.ModelKey, token), await source.LoadModelAsync(separate.ModelKey, token));
        Assert.True(source.TryGetNodeIndex(catalog.Entries[0], nested.Id, out var originalNode));
        Assert.Equal(1, originalNode);
        Assert.False(source.TryGetNodeIndex(catalog.Entries[1], nested.Id, out _));
        Assert.False(source.TryGetNodeIndex(catalog.Entries[0], separate.Id, out _));
    }

    /// <summary>Matching names and generations cannot authorize another source's catalog entry or source navigation.</summary>
    [Fact]
    public async Task EqualLabelsAndGenerationsDoNotAuthorizeForeignEntries()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = Create(DdmWorldTestFixture.Placed(), new DdmWorldTestOwner(), sourceCancellation: token);
        await using var second = Create(DdmWorldTestFixture.Placed(), new DdmWorldTestOwner(), sourceCancellation: token);
        var own = first.DefaultEntry;
        var foreign = second.DefaultEntry;
        Assert.Equal(own.Id, foreign.Id);
        Assert.Equal(own.SourceGeneration, foreign.SourceGeneration);
        Assert.NotSame(own, foreign);
        await Assert.ThrowsAsync<ArgumentException>(async () => await first.LoadSceneAsync(foreign, token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await first.LoadMapAsync(foreign, token));
        Assert.False(first.TryGetNodeIndex(foreign, 1, out _));
        Assert.False(first.TryGetNodeIndex(own, 0, out _));
        Assert.False(first.TryGetNodeIndex(own, ulong.MaxValue, out _));
        Assert.True(first.TryGetNodeIndex(own, 1, out var node));
        Assert.Equal(0, node);
        Assert.Null(await first.LoadModelAsync("missing-model", token));
        Assert.Null(await first.LoadSpriteAsync("missing-sprite", token));
        var layout = new ScenePoseEvaluator(first.Scene, token).CreateWorkspace(0, token);
        var firstPicker = new SceneTriangleInspectionProvider(first, first.CurrentGeneration, layout,
            new SceneTriangleInspectionLimits(8, 8, 16, 8), token);
        var secondPicker = new SceneTriangleInspectionProvider(second, second.CurrentGeneration, layout,
            new SceneTriangleInspectionLimits(8, 8, 16, 8), token);
        Assert.NotEqual(new InspectionTarget(firstPicker.Domain, 0), new InspectionTarget(secondPicker.Domain, 0));
    }

    /// <summary>A source replacement invalidates old loads and navigation while retaining ownership for explicit disposal.</summary>
    [Fact]
    public async Task SourceCancellationInvalidatesAuthorityWithoutReleasingInputEarly()
    {
        var token = TestContext.Current.CancellationToken;
        using var replacement = new CancellationTokenSource();
        var owner = new DdmWorldTestOwner();
        await using var source = Create(DdmWorldTestFixture.Placed(), owner, sourceCancellation: replacement.Token);
        var entry = source.DefaultEntry;
        var scene = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(entry, token));
        var instance = scene.Document.Instances[0];
        await replacement.CancelAsync();
        Assert.NotEqual(entry.SourceGeneration, source.CurrentGeneration);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.LoadSceneAsync(entry, token));
        Assert.Equal(replacement.Token, error.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.LoadCatalogAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.LoadModelAsync(instance.ModelKey, token));
        Assert.False(source.TryGetNodeIndex(entry, instance.Id, out _));
        Assert.Null(scene.DescribeElement!(instance.Id));
        Assert.Equal(0, owner.Attempts);
        await source.DisposeAsync();
        Assert.True(owner.Released);
    }

    /// <summary>Canceling one request neither releases the source nor prevents a later current request.</summary>
    [Fact]
    public async Task OperationCancellationRetainsInputAndAllowsLaterLoad()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = new DdmWorldTestOwner();
        await using var source = Create(DdmWorldTestFixture.Placed(), owner, sourceCancellation: token);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await source.LoadSceneAsync(source.DefaultEntry, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, owner.Attempts);
        Assert.Equal(source.DefaultEntry.SourceGeneration, source.CurrentGeneration);
        Assert.NotNull(await source.LoadSceneAsync(source.DefaultEntry, token));
    }

    /// <summary>The world source retains the original acquired lease after the source root retires.</summary>
    [Fact]
    public async Task SourceReplacementRetainsOriginalLeaseUntilWorldRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        var resource = new DdmWorldTestOwner();
        await using var input = new MediaInputOwner(resource);
        var lease = input.AcquireLease();
        await using var source = Create(DdmWorldTestFixture.Placed(), lease, sourceCancellation: token);
        await input.DisposeAsync();
        Assert.False(resource.Released);
        Assert.Throws<ObjectDisposedException>(() => input.AcquireLease());
        Assert.NotNull(await source.LoadSceneAsync(source.DefaultEntry, token));
        await source.DisposeAsync();
        Assert.True(resource.Released);
        Assert.Equal(1, resource.Attempts);
    }

    /// <summary>Concurrent retirement closes admission immediately and keeps the source until its release attempt finishes.</summary>
    [Fact]
    public async Task ConcurrentDisposalDrainsOneOwnerAndClosesAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new DdmWorldTestOwner { ReleaseGate = release.Task };
        var source = Create(DdmWorldTestFixture.Placed(), owner, sourceCancellation: token);
        var entry = source.DefaultEntry;
        var generation = source.CurrentGeneration;
        var firstRelease = source.DisposeAsync();
        var first = firstRelease.AsTask();
        try
        {
            await owner.Entered.Task.WaitAsync(token);
            var secondRelease = source.DisposeAsync();
            var second = secondRelease.AsTask();
            Assert.Same(first, second);
            Assert.False(first.IsCompleted);
            Assert.False(owner.Released);
            Assert.NotEqual(generation, source.CurrentGeneration);
            Assert.False(source.TryGetNodeIndex(entry, 1, out _));
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.LoadSceneAsync(entry, token));
            release.TrySetResult();
            await first.WaitAsync(token);
            await second.WaitAsync(token);
            Assert.True(owner.Released);
            Assert.Equal(1, owner.Attempts);
        }
        finally
        {
            release.TrySetResult();
            await source.DisposeAsync();
        }
    }

    /// <summary>A failed final lease stays on the same source for retry without reopening source admission.</summary>
    [Fact]
    public async Task FailedFinalLeaseCanRetryWithoutRepeatingSuccessfulPrerequisites()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new DdmWorldTestOwner();
        var failing = new DdmWorldTestOwner { FailuresRemaining = 1 };
        await using var input = new MediaInputOwner(first, failing);
        var lease = input.AcquireLease();
        var source = Create(DdmWorldTestFixture.Placed(), lease, sourceCancellation: token);
        await input.DisposeAsync();
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(async () => await source.DisposeAsync());
            Assert.Same(failing.Failure, error);
            Assert.True(first.Released);
            Assert.False(failing.Released);
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.LoadCatalogAsync(token));
            await source.DisposeAsync();
            Assert.True(failing.Released);
            Assert.Equal(1, first.Attempts);
            Assert.Equal(2, failing.Attempts);
        }
        finally
        {
            failing.FailuresRemaining = 0;
            await source.DisposeAsync();
        }
    }

    /// <summary>Admits an opaque placed document and transfers only the supplied exact input owner.</summary>
    private static DdmWorldDocumentSource Create(NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument document,
        IAsyncDisposable owner, long generation = 17, CancellationToken sourceCancellation = default)
    {
        Assert.True(DdmWorldDocumentSource.TryCreate(document, "original.ddm", generation, owner,
            out var source, out var reason, sourceCancellation, TestContext.Current.CancellationToken), reason);
        return source;
    }
}
