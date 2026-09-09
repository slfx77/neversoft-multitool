using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8SceneCommandTests
{
    [Fact]
    public void OriginalJarExportsLogicalImagesLayersAndSourceGeneratedManifest()
    {
        WithJar((input, output) =>
        {
            Assert.Equal(0, P8SceneCommand.Execute(input, output, 0, width: 128, height: 160));
            Assert.Equal(9, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "level_00", "scene.json")));
            Assert.Equal(12000, manifest.RootElement.GetProperty("projection").GetInt32());
            Assert.Equal(2, manifest.RootElement.GetProperty("level").GetProperty("placements").GetArrayLength());
            Assert.False(manifest.RootElement.GetProperty("images")[0].TryGetProperty("pixels", out _));
            var png = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "level_00", "layer_00.png")));
            Assert.True(png.Success);
            Assert.Equal(new byte[] { 255, 0, 0, 255 },
                png.Textures[0].Pixels.AsSpan((79 * 128 + 63) * 4, 4).ToArray());
        });
    }

    [Fact]
    public void InvalidCropFailsBeforeAnyImagesAreWritten()
    {
        WithJar((input, output) =>
        {
            Assert.Equal(0, P8SceneCommand.Execute(input, output + "-control", 0, width: 128, height: 160));
            Assert.Equal(1, P8SceneCommand.Execute(input, output, x: int.MaxValue, width: 128, height: 160));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, P8SceneCommand.Execute(input, output, width: 128, height: 0));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void AliasPreflightChecksLaterManifestBeforeWritingEarlierImages()
    {
        WithJar((input, output) =>
        {
            Assert.Equal(0, P8SceneCommand.Execute(input, output + "-control", 0));
            var directory = Path.Combine(output, "level_00");
            Directory.CreateDirectory(directory);
            var destination = Path.Combine(directory, "scene.json");
            // Existing source-safe policy treats an equal-content output as a
            // possible hard-link alias. Preserve that conservative policy.
            File.Copy(input, destination);
            var source = File.ReadAllBytes(input);
            Assert.Equal(1, P8SceneCommand.Execute(input, output, 0));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.Equal(source, File.ReadAllBytes(destination));
        });
    }

    [Fact]
    public void MalformedStandaloneInputReturnsFailureWithoutOutput()
    {
        WithJar((input, output) =>
        {
            File.WriteAllBytes(input, [1, 2, 3]);
            Assert.Equal(1, P8SceneCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
        });
    }

    private static void WithJar([JetBrains.Annotations.InstantHandle] Action<string, string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "p8-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, P8SceneFileTests.Fixture());
            var parsed = P8SceneFile.Read(input);
            Assert.Equal(5, parsed.Levels.Count);
            P8SceneRenderer.Preflight(parsed, parsed.Levels[0], new P8SceneView(0, 0, 128, 160));
            test(input, Path.Combine(directory, "output"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}