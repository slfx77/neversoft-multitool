using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacSceneCommandTests
{
    [Fact]
    public void Execute_StandaloneSceneWritesCompositePlaneAndSourceManifest()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "scene.bin");
            var source = ZodiacCorpus.MinimalScene();
            File.WriteAllBytes(input, source);
            var output = Path.Combine(root, "rendered");
            Assert.Equal(0, ZodiacSceneCommand.Execute(input, output, true, TestContext.Current.CancellationToken));
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(output, "*.png").Length);
            var png = File.ReadAllBytes(Path.Combine(output, "scene.png"));
            Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
            Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-scene-manifest.json")));
            var scene = Assert.Single(manifest.RootElement.GetProperty("scenes").EnumerateArray());
            Assert.Equal(3, scene.GetProperty("tileCount").GetInt32());
            Assert.Equal(1, scene.GetProperty("planes").GetArrayLength());
            Assert.Contains("Runtime model placement", manifest.RootElement.GetProperty("limitations").GetString());
        });
    }

    [Fact]
    public void Execute_InvalidSceneAndOutputAliasLeaveSourceUntouched()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "scene.png");
            var source = ZodiacCorpus.MinimalScene();
            File.WriteAllBytes(input, source);
            Assert.Equal(1, ZodiacSceneCommand.Execute(input, root));
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.False(File.Exists(Path.Combine(root, "zodiac-scene-manifest.json")));
            var output = Path.Combine(root, "rendered");
            File.WriteAllBytes(input, [1, 2, 3]);
            Assert.Equal(1, ZodiacSceneCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void Execute_PreCancelledStopsBeforeReadingOrWriting()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacSceneCommand.Execute("missing", null, token: new CancellationToken(true)));
    }

    private static void InTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-scene-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}