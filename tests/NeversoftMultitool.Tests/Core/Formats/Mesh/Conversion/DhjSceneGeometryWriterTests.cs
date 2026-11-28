using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DhjSceneGeometryWriterTests
{
    [Fact]
    public void AuthoredCellsFrameZeroPoseAndSeparateStaticSkyPreserveBindingsAndNormals()
    {
        var source = DhjSceneFixture.Resources();
        var calls = new Dictionary<string, int>();
        var result = DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "fixture", member =>
        {
            calls[member] = calls.GetValueOrDefault(member) + 1;
            return source.GetValueOrDefault(member);
        }, TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Instances.Length);
        Assert.Equal(2, result.Scene.Meshes.Count);
        Assert.Equal(6, result.Scene.TriangleCount);
        Assert.Equal(3, result.Sky.TriangleCount);
        var composition = Assert.Single(result.Scene.NativeMetadata.OfType<DhjLevelCompositionMetadata>());
        Assert.Empty(result.Sky.NativeMetadata.OfType<DhjLevelCompositionMetadata>());
        Assert.Equal("dhj_level_composition", NativeRenderMetadataJson.ToDictionary(composition)["kind"]);
        Assert.True(result.Scene.PreserveVertexNormals);
        Assert.Equal(new Vector3(13, 5, 7), result.Scene.Meshes[0].Primitives[0].Vertices[0].Position);
        Assert.Equal(new Vector3(11, 31, 7), result.Scene.Meshes[0].Primitives[1].Vertices[3].Position);
        Assert.Equal(new Vector3(4096, 10, 8192), result.Scene.Meshes[1].Primitives[0].Vertices[0].Position);
        Assert.All(result.Scene.Nodes, node => Assert.Equal(Matrix4x4.Identity, node.Transform));
        Assert.Equal(2, result.Scene.Textures.Count);
        Assert.Equal(2, result.Scene.Materials.Count);
        Assert.All(result.Scene.Textures, texture => Assert.True(texture.NearestFilter));
        Assert.All(result.Instances, instance =>
        {
            Assert.True(instance.HasAction);
            Assert.Equal(32, instance.Placement.Flags);
        });
        Assert.False(calls.ContainsKey("data/3d/sky.mtra"));
        Assert.All(calls.Values, count => Assert.Equal(1, count));
        Assert.All(result.Sky.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
        Assert.All(result.Scene.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
        Assert.Equal(new Vector3(8, 22, 0), result.Sky.Meshes[1].Primitives[0].Vertices[3].Position);
    }

    [Fact]
    public void MissingAndMalformedMandatoryResourcesAndCancellationFailWithoutPartialResult()
    {
        var source = DhjSceneFixture.Resources();
        source.Remove("data/3d/atlas.bmp");
        Assert.Throws<FileNotFoundException>(() =>
            DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "missing", source.GetValueOrDefault, TestContext.Current.CancellationToken));
        source = DhjSceneFixture.Resources();
        source["data/3d/piece.mtra"] = [0];
        Assert.Throws<InvalidDataException>(() =>
            DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "bad", source.GetValueOrDefault, TestContext.Current.CancellationToken));
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() => DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "cancel",
            _ =>
            {
                calls++;
                return null;
            }, new CancellationToken(true)));
        Assert.Equal(0, calls);
        Assert.Throws<InvalidDataException>(() =>
            DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "large", _ => new byte[4 * 1024 * 1024 + 1], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void HiddenPlacementsChargeCompleteSourceWorkAndObserveCancellationAfterResourceLoad()
    {
        var source = DhjSceneFixture.Resources();
        source["data/3d/piece.mbac"] = DhjSceneFixture.HiddenModel();
        source.Remove("data/3d/piece.mtra");
        var small = DhjSceneGeometryWriter.Build(DhjSceneFixture.RepeatedPlacements(1), "hidden", source.GetValueOrDefault, TestContext.Current.CancellationToken);
        Assert.Equal(0, small.Scene.TriangleCount);
        Assert.All(small.Instances, instance => Assert.Equal(0, instance.SubmittedTriangles));
        var failure = Assert.Throws<InvalidDataException>(() =>
            DhjSceneGeometryWriter.Build(DhjSceneFixture.RepeatedPlacements(128), "budget", source.GetValueOrDefault, TestContext.Current.CancellationToken));
        Assert.Contains("transformed-source", failure.Message);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() => DhjSceneGeometryWriter.Build(DhjSceneFixture.Track(), "cancel",
            member =>
            {
                calls++;
                var bytes = source.GetValueOrDefault(member);
                cancellation.Cancel();
                return bytes;
            }, cancellation.Token));
        Assert.Equal(1, calls);
    }
}
