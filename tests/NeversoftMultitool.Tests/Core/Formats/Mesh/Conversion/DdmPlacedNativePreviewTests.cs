using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Separates placed native admission from ordinary model preview and unchanged conversion fallback.</summary>
public sealed class DdmPlacedNativePreviewTests
{
    /// <summary>Placement admission is explicit and cannot accidentally broaden ordinary preview or export adapters.</summary>
    [Fact]
    public void PlacedEntryPointPreservesOrdinaryAndExportAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var placed = DdmWorldTestFixture.Placed();
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(placed, "source.ddm", out var scene,
            out var reason, token), reason);
        Assert.Equal("source.ddm", scene.SourceIdentity);
        Assert.Equal(placed.Nodes.Select(static node => node.Transform), scene.Nodes.Select(static node => node.LocalTransform));
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativePreview(placed, out _, out _, token));
        Assert.False(DdmNeutralSceneAdapter.TryAdapt(placed, out _, out _, token));

        var ordinary = DdmWorldTestFixture.WithKind(placed, ModelSourceKind.Ddm);
        ordinary.Materials[0].NativeMetadata.Clear();
        ordinary.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 2, string.Empty, 255, 255, 255, 255));
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativePreview(ordinary, out _, out reason, token), reason);
        Assert.True(DdmNeutralSceneAdapter.TryAdapt(ordinary, out _, out reason, token), reason);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(ordinary, "source.ddm", out _, out _, token));
    }

    /// <summary>Unsupported source rendering remains explicit and never transfers an input owner into a partial world.</summary>
    [Theory]
    [InlineData("blend")]
    [InlineData("draw-order")]
    [InlineData("alpha")]
    [InlineData("texture")]
    [InlineData("sky")]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("native-primitive")]
    public async Task UnsupportedPlacedCapabilitiesRetainCallerOwnership(string capability)
    {
        var token = TestContext.Current.CancellationToken;
        var document = DdmWorldTestFixture.Placed();
        switch (capability)
        {
            case "blend":
                document.Materials[0].NativeMetadata.Clear();
                document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(1, 0, string.Empty, 255, 255, 255, 255));
                break;
            case "draw-order":
                document.Materials[0].NativeMetadata.Clear();
                document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 1, string.Empty, 255, 255, 255, 255));
                break;
            case "alpha":
                document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
                break;
            case "texture":
                document.Materials[0].NativeMetadata.Clear();
                document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 0, "missing", 255, 255, 255, 255));
                break;
            case "sky":
                var node = document.Nodes[0];
                document.Nodes[0] = new ModelNode { Name = "sky__same", MeshIndex = node.MeshIndex, Transform = node.Transform };
                break;
            case "animation":
                document.Animations.Add(new ModelAnimation { Name = "unsupported" });
                break;
            case "skin":
                document.Skeletons.Add(new ModelSkeleton { Name = "unsupported" });
                break;
            case "native-primitive":
                document.Meshes[0].Primitives[0].NativeMetadata.Add(new MeshDrawOrderMetadata(1, 1, 0, 0, 0, 0.1f));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(capability));
        }
        var owner = new DdmWorldTestOwner();
        await using (owner)
        {
            Assert.False(DdmWorldDocumentSource.TryCreate(document, "source.ddm", 1, owner,
                out var source, out var reason, sourceCancellation: token, cancellationToken: token));
            Assert.Null(source);
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.Equal(0, owner.Attempts);
            Assert.False(owner.Released);
        }
        Assert.Equal(1, owner.Attempts);
    }

    /// <summary>Canceling preparation transfers no ownership and cannot expose copied partial geometry.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledFactoryRetainsExactTokenAndCallerOwnership(bool sourceCanceled)
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await using var owner = new DdmWorldTestOwner();
        var error = Assert.Throws<OperationCanceledException>(() => DdmWorldDocumentSource.TryCreate(
            DdmWorldTestFixture.Placed(), "source.ddm", 1, owner, out _, out _,
            sourceCanceled ? cancellation.Token : CancellationToken.None,
            sourceCanceled ? TestContext.Current.CancellationToken : cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>The native snapshot copies authored vertex storage and retains no mutable application geometry.</summary>
    [Fact]
    public void PlacedPreparationOwnsVertexStorageWithoutMutatingSource()
    {
        var token = TestContext.Current.CancellationToken;
        var document = DdmWorldTestFixture.Placed();
        var primitive = document.Meshes[0].Primitives[0];
        var original = primitive.Vertices[0];
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, "source.ddm", out var scene,
            out var reason, token), reason);
        Assert.Equal(original, primitive.Vertices[0]);
        primitive.Vertices[0] = original with { Position = new Vector3(999) };
        Assert.Equal(original.Position, scene.Meshes[0].Primitives[0].Vertices[0].Position);
        Assert.Equal(document.Nodes[0].Transform, scene.Nodes[0].LocalTransform);
        Assert.Equal(document.Nodes[1].Transform, scene.Nodes[1].LocalTransform);
    }
}
