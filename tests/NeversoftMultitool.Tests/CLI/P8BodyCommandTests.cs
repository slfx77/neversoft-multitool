using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8BodyCommandTests(TestPaths paths)
{
    [Fact]
    public void OriginalJarExportsExactCellsAndReflectionIndependentManifestAndCanRepeat()
    {
        WithJar((input, output, resources, canvas) =>
        {
            Assert.Equal(0, P8BodyCommand.Execute(input, output));
            Assert.Equal(0, P8BodyCommand.Execute(input, output));
            Assert.Equal(3, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "body.json")));
            Assert.Equal("runtime-rotations", manifest.RootElement.GetProperty("cacheMode").GetString());
            var atlas = manifest.RootElement.GetProperty("data").GetProperty("atlases")[0];
            Assert.Equal(56, atlas.GetProperty("resourceId").GetInt32());
            Assert.False(atlas.TryGetProperty("pixels", out _));
            var cell = atlas.GetProperty("cells")[1];
            Assert.Equal(4, cell.GetProperty("orientations").GetArrayLength());
            Assert.False(cell.TryGetProperty("pixels", out _));
            var image = StandardImageFile.Parse(
                File.ReadAllBytes(Path.Combine(output, cell.GetProperty("fileName").GetString()!)));
            Assert.True(image.Success);
            Assert.Equal(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, Assert.Single(image.Textures).Pixels);
        });
    }

    [Fact]
    public void ManifestAliasIsCheckedBeforeAnyEarlierAtlasOrCellWrite()
    {
        WithJar((input, output, _, _) =>
        {
            Assert.Equal(0, P8BodyCommand.Execute(input, output + "-control"));
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "body.json");
            // Retain the existing helper's documented conservative equal-content
            // alias policy; the command does not add a new content comparison.
            File.Copy(input, destination);
            var original = File.ReadAllBytes(input);
            Assert.Equal(1, P8BodyCommand.Execute(input, output));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(original, File.ReadAllBytes(destination));
        });
    }

    [Fact]
    public void MalformedAtlasAndUnknownSourceRevisionFailBeforeOutput()
    {
        WithJar((input, output, resources, canvas) =>
        {
            Assert.Equal(0, P8BodyCommand.Execute(input, output + "-control"));
            resources[56] = resources[56][..^1];
            var malformed = Path.Combine(Path.GetDirectoryName(input)!, "malformed.jar");
            P8SceneFileTests.WriteJar(malformed, resources, canvasBytes: canvas);
            Assert.Equal(1, P8BodyCommand.Execute(malformed, output));
            Assert.False(Directory.Exists(output));
            var (lookup, metrics, atlas) = P8BodyFileTests.Fixture();
            var unknown = Path.Combine(Path.GetDirectoryName(input)!, "unknown.jar");
            P8SceneFileTests.WriteJar(unknown,
                new Dictionary<int, byte[]> { [51] = lookup, [52] = metrics, [56] = atlas });
            var error = Assert.Throws<InvalidDataException>(() => P8BodyFile.Read(unknown, TestContext.Current.CancellationToken));
            Assert.Contains("source profile", error.Message, StringComparison.Ordinal);
            Assert.Equal(1, P8BodyCommand.Execute(unknown, output));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void CancellationDoesNotCreateOutput()
    {
        WithJar((input, output, _, _) =>
        {
            Assert.Equal(1, P8BodyCommand.Execute(input, output, new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    private void WithJar(Action<string, string, Dictionary<int, byte[]>, byte[]> action)
    {
        var reference = MobileCorpus.Package(paths.SampleBuildsDir, "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a",
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a"));
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var jar = ZipFile.OpenRead(reference);
        using var stream = jar.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var (lookup, metrics, atlas) = P8BodyFileTests.Fixture();
        var resources = new Dictionary<int, byte[]> { [51] = lookup, [52] = metrics, [56] = atlas };
        var directory = Path.Combine(Path.GetTempPath(), "p8-body-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, resources, canvasBytes: canvas);
            Assert.Single(P8BodyFile.Read(input).Data.Atlases);
            action(input, Path.Combine(directory, "output"), resources, canvas);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}