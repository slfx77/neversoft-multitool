using System.Text.Json;
using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MascotModelPoseCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mascot-pose-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void ExplicitFractionalPoseWritesResolvedPatternsAndEveryOriginalActionField()
    {
        var model = Source("source/model.mbac", MascotModelFixture.Build(conditionalQuad: true));
        var action = Source("source/model.mtra", MascotPoseFixture.Build());
        var output = Path.Combine(_root, "output");
        Assert.Equal(0,
            MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions(action, Frame: 5.5), token: TestContext.Current.CancellationToken));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "model.json")));
        var root = json.RootElement;
        Assert.Equal(2u, root.GetProperty("patternMask").GetUInt32());
        Assert.Equal(3, root.GetProperty("exportTriangles").GetInt32());
        var metadata = root.GetProperty("action");
        Assert.Equal(5.5, metadata.GetProperty("sourceFrame").GetDouble());
        Assert.Equal(12345u, metadata.GetProperty("declaredDataSize").GetUInt32());
        Assert.Equal(2, metadata.GetProperty("boneCount").GetInt32());
        var clip = Assert.Single(metadata.GetProperty("actions").EnumerateArray());
        Assert.Equal(10, clip.GetProperty("frameCount").GetInt32());
        Assert.Equal(6, clip.GetProperty("bones")[1].GetProperty("type").GetInt32());
        var keys = clip.GetProperty("bones")[1].GetProperty("translation");
        Assert.Equal(2, keys.GetArrayLength());
        Assert.Equal(4, keys[1].GetProperty("values")[0].GetInt32());
        Assert.Equal(2u, clip.GetProperty("dynamicPatterns")[1].GetProperty("mask").GetUInt32());
        Assert.Equal(Convert.ToHexStringLower(MascotPoseFixture.Build()[^20..]),
            metadata.GetProperty("footerHex").GetString());
        Assert.Equal(MascotModelFixture.Build(conditionalQuad: true), File.ReadAllBytes(model));
        Assert.Equal(MascotPoseFixture.Build(), File.ReadAllBytes(action));
    }

    [Fact]
    public void FullyCollapsedAuthoredPoseRetainsAllSourceFacesAndProducesValidEmptyGlb()
    {
        var model = Source("source/model.mbac", MascotModelFixture.Build());
        var action = Source("source/model.mtra", MascotPoseFixture.Build(true));
        var output = Path.Combine(_root, "output");
        Assert.Equal(0, MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions(action), token: TestContext.Current.CancellationToken));
        using var stream = File.OpenRead(Path.Combine(output, "model.glb"));
        Assert.Empty(ModelRoot.ReadGLB(stream).LogicalMeshes);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "model.json")));
        var root = json.RootElement;
        Assert.Equal(3, root.GetProperty("submittedTriangles").GetInt32());
        Assert.Equal(0, root.GetProperty("exportTriangles").GetInt32());
        Assert.Equal(3, root.GetProperty("omittedCoincidentTriangles").GetArrayLength());
        Assert.Equal(2, root.GetProperty("polygons").GetArrayLength());
        Assert.Equal(MascotPoseFixture.Build(true), File.ReadAllBytes(action));
    }

    [Fact]
    public void ExplicitActionAliasIsProtectedBeforeAnyOutputWrite()
    {
        var model = Source("source/model.mbac", MascotModelFixture.Build());
        var action = Source("external/model.json", MascotPoseFixture.Build());
        var output = Path.GetDirectoryName(action)!;
        Assert.Equal(1, MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions(action), token: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(output, "model.glb")));
        Assert.Equal(MascotPoseFixture.Build(), File.ReadAllBytes(action));
    }

    [Fact]
    public void AmbiguousBatchInvalidSelectionAndMalformedActionLeaveOutputsAbsent()
    {
        var model = Source("source/a.mbac", MascotModelFixture.Build());
        Source("source/b.mbac", MascotModelFixture.Build());
        var action = Source("source/model.mtra", MascotPoseFixture.Build());
        var output = Path.Combine(_root, "output");
        Assert.Equal(1,
            MascotModelCommand.Execute(Path.GetDirectoryName(model)!, output,
                pose: new MascotModelCommand.PoseOptions(action), token: TestContext.Current.CancellationToken));
        Assert.Equal(1,
            MascotModelCommand.Execute(model, output,
                pose: new MascotModelCommand.PoseOptions(action, Frame: double.PositiveInfinity), token: TestContext.Current.CancellationToken));
        Assert.Equal(1, MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions(action, 1), token: TestContext.Current.CancellationToken));
        Assert.Equal(1,
            MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions("", Frame: 1), token: TestContext.Current.CancellationToken));
        var bad = Source("external/bad.mtra", [0]);
        Assert.Equal(1, MascotModelCommand.Execute(model, output, pose: new MascotModelCommand.PoseOptions(bad), token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
    }

    private string Source(string relative, byte[] data)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }
}