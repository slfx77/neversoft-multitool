using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MascotModelCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mascot-model-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void StaticTexturedExportProducesGlbAndFullReflectionFreeManifest()
    {
        var input = Source("model.mbac", MascotModelFixture.Build());
        var texture = Source("texture.bmp", MascotModelFixture.Bmp());
        var output = Path.Combine(_root, "export");
        Assert.Equal(0, MascotModelCommand.Execute(input, output, texture, token: TestContext.Current.CancellationToken));
        var glb = File.ReadAllBytes(Path.Combine(output, "model.glb"));
        Assert.Equal(0x46546C67u, BitConverter.ToUInt32(glb));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "model.json")));
        Assert.Equal(4, manifest.RootElement.GetProperty("vertices").GetArrayLength());
        Assert.Equal(2, manifest.RootElement.GetProperty("polygons").GetArrayLength());
        Assert.Equal(2, manifest.RootElement.GetProperty("bones").GetArrayLength());
        Assert.Equal(3, manifest.RootElement.GetProperty("exportTriangles").GetInt32());
        Assert.Equal(3, manifest.RootElement.GetProperty("submittedTriangles").GetInt32());
        Assert.Empty(manifest.RootElement.GetProperty("omittedCoincidentTriangles").EnumerateArray());
        Assert.Equal(0, manifest.RootElement.GetProperty("texture").GetProperty("keyPaletteIndex").GetInt32());
        Assert.Equal(MascotModelFixture.Build(), File.ReadAllBytes(input));
        Assert.Equal(MascotModelFixture.Bmp(), File.ReadAllBytes(texture));
    }

    [Fact]
    public void CoincidentTriangleOmissionHasTruthfulCountsAndOriginalVertexIndices()
    {
        var source = MascotModelFixture.Build();
        var parsed = MascotCapsuleModel.Parse(source, TestContext.Current.CancellationToken);
        source = MascotModelFixture.ReplaceBits(source,
            parsed.Polygons[0].BitOffset + parsed.MaterialBits + 2 * parsed.IndexBits,
            parsed.IndexBits, parsed.Polygons[0].Indices[1]);
        var input = Source("coincident.mbac", source);
        var output = Path.Combine(_root, "export");
        Assert.Equal(0, MascotModelCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "coincident.json")));
        var root = manifest.RootElement;
        Assert.Equal(3, root.GetProperty("submittedTriangles").GetInt32());
        Assert.Equal(2, root.GetProperty("exportTriangles").GetInt32());
        var omitted = Assert.Single(root.GetProperty("omittedCoincidentTriangles").EnumerateArray());
        Assert.Equal(0, omitted.GetProperty("sourcePolygonIndex").GetInt32());
        Assert.Equal([0, 1, 2],
            omitted.GetProperty("corners").EnumerateArray().Select(value => value.GetInt32()));
        Assert.Equal([0, 1, 1],
            omitted.GetProperty("sourceVertexIndices").EnumerateArray().Select(value => value.GetInt32()));
        Assert.Equal([0, 1, 1],
            root.GetProperty("polygons")[0].GetProperty("indices").EnumerateArray().Select(value => value.GetInt32()));
        Assert.Equal(source, File.ReadAllBytes(input));
    }

    [Fact]
    public void AdjacentOriginalManifestCollisionRejectsWholePlanBeforeGlbWrite()
    {
        var input = Source("model.mbac", MascotModelFixture.Build());
        var original = Source("model.json", "original adjacent data"u8.ToArray());
        Assert.Equal(1, MascotModelCommand.Execute(input, Path.GetDirectoryName(input)!, token: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(input)!, "model.glb")));
        Assert.Equal("original adjacent data", File.ReadAllText(original));
    }

    [Fact]
    public void InvalidLaterModelLeavesEarlierModelUnwritten()
    {
        Source("a.mbac", MascotModelFixture.Build());
        Source("z.mbac", [0]);
        var output = Path.Combine(_root, "export");
        Assert.Equal(1, MascotModelCommand.Execute(Path.Combine(_root, "source"), output, token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void CancellationAndBatchTextureAmbiguityProduceNoOutputs()
    {
        var input = Source("a.mbac", MascotModelFixture.Build());
        Source("b.mbac", MascotModelFixture.Build());
        var texture = Source("texture.bmp", MascotModelFixture.Bmp());
        var output = Path.Combine(_root, "export");
        Assert.Equal(1, MascotModelCommand.Execute(input, output, token: new CancellationToken(true)));
        Assert.Equal(1, MascotModelCommand.Execute(Path.GetDirectoryName(input)!, output, texture, token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
    }

    private string Source(string name, byte[] data)
    {
        var directory = Path.Combine(_root, "source");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, data);
        return path;
    }
}