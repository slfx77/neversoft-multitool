using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class DhjSceneCommandTests(TestPaths paths) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dhj-scene-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void UnrecognizedProfileAndCancellationCreateNoOutputs()
    {
        var input = Path.Combine(_root, "source");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "bi.class"), [0]);
        var output = Path.Combine(_root, "output");
        Assert.Equal(1, DhjSceneCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
        Assert.Equal(1, DhjSceneCommand.Execute(input, output, token: new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
    }

    [CorpusFact]
    public void KnownSourceProfileExportsBodySkyAndFullReflectionFreeMetadata()
    {
        var input = Prepare();
        var output = Path.Combine(_root, "output");
        Assert.Equal(0, DhjSceneCommand.Execute(input, output));
        Assert.True(File.Exists(Path.Combine(output, "sample", "scene.glb")));
        Assert.True(File.Exists(Path.Combine(output, "sample", "sky.glb")));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "sample", "scene.json")));
        var root = json.RootElement;
        Assert.Equal(8, root.GetProperty("sourceClassSha256").EnumerateObject().Count());
        Assert.Equal(2, root.GetProperty("placements").GetArrayLength());
        Assert.Equal(6, root.GetProperty("sceneOutput").GetProperty("exportTriangles").GetInt32());
        Assert.Equal(3, root.GetProperty("skyOutput").GetProperty("exportTriangles").GetInt32());
        Assert.Equal(1, root.GetProperty("track").GetProperty("startCell").GetProperty("x").GetInt32());
        Assert.Equal(4, root.GetProperty("models")[0].GetProperty("data").GetProperty("vertices").GetArrayLength());
        Assert.Equal(2, root.GetProperty("models")[0].GetProperty("action").GetProperty("boneCount").GetInt32());
    }

    [CorpusFact]
    public void AdjacentOriginalOutputAliasAndMalformedLaterTrackRejectWholePlan()
    {
        var input = Prepare();
        var original = Path.Combine(input, "sample", "scene.json");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.WriteAllText(original, "original source");
        Assert.Equal(1, DhjSceneCommand.Execute(input, input));
        Assert.False(File.Exists(Path.Combine(input, "sample", "scene.glb")));
        Assert.False(File.Exists(Path.Combine(input, "sample", "sky.glb")));
        Assert.Equal("original source", File.ReadAllText(original));
        File.WriteAllBytes(Path.Combine(input, "data", "3d", "z.track"), [0]);
        var output = Path.Combine(_root, "output");
        Assert.Equal(1, DhjSceneCommand.Execute(input, output));
        Assert.False(Directory.Exists(output));
    }

    private string Prepare()
    {
        const string package = "1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04";
        var path = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(path), "Imported Downhill Jam source-profile classes unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
        var input = Path.Combine(_root, "source");
        Directory.CreateDirectory(input);
        using var archive = ZipFile.OpenRead(path);
        foreach (var member in DhjSceneFixture.ProfileMembers)
        {
            using var source = archive.GetEntry(member)!.Open();
            using var target = File.Create(Path.Combine(input, member));
            source.CopyTo(target);
        }

        foreach (var pair in DhjSceneFixture.Resources())
        {
            var file = Path.Combine(input, pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, pair.Value);
        }

        return input;
    }
}