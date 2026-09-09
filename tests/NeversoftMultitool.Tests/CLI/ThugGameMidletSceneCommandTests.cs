using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThugGameMidletSceneCommandTests
{
    [Fact]
    public void DirectoryExport_PreservesAllSourcesAndAuthoredSceneBindings()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletSceneFixture.Create();
            fixture.WriteDirectory(source);
            var before = Directory.GetFiles(source).ToDictionary(path => path, File.ReadAllBytes);
            Assert.Equal(0, ThugGameMidletSceneCommand.Execute(source, output));
            foreach (var (path, bytes) in before)
            {
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }

            Assert.Equal(7, Directory.GetFiles(output, "scene.json", SearchOption.AllDirectories).Length);
            var level = Path.Combine(output, "level_06");
            var parsed = ThugGameMidletSceneFile.Parse(fixture.Resource);
            Assert.Equal(parsed.ResourceFile.Metadata, File.ReadAllBytes(Path.Combine(level, "level_metadata.bin")));
            Assert.Equal(parsed.AdjacencyBytes, File.ReadAllBytes(Path.Combine(level, "draw_adjacency.bin")));
            Assert.Equal(parsed.ResourceFile.Resources[1].Png,
                File.ReadAllBytes(Path.Combine(level, "images", "image_001_s1moto.png")));
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(level, "scene.json")));
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(fixture.Resource)),
                manifest.RootElement.GetProperty("sourceSha256").GetString());
            var scene = manifest.RootElement.GetProperty("scene");
            Assert.Equal(-12, scene.GetProperty("instances")[0].GetProperty("elevation").GetInt32());
            Assert.Equal([1, 0],
                scene.GetProperty("adjacency")[0].GetProperty("instanceIds").EnumerateArray()
                    .Select(item => item.GetInt32()));
            Assert.Equal(19, scene.GetProperty("segments")[1].GetProperty("cumulativeEndXExclusive").GetInt32());
            Assert.False(scene.GetProperty("resourceFile").TryGetProperty("metadata", out _));
            Assert.Contains("no rendered scene", manifest.RootElement.GetProperty("limitations").GetString());
        });
    }

    [Fact]
    public void SingleFileExport_IsDirectAndProtectsAdjacentSourceFiles()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletSceneFixture.Create();
            fixture.WriteDirectory(source);
            var path = Path.Combine(source, "l3.bin");
            Assert.Equal(0, ThugGameMidletSceneCommand.Execute(path, output));
            Assert.True(File.Exists(Path.Combine(output, "scene.json")));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(output, "images"), "*.png").Length);
            var neighbor = Path.Combine(source, "scene.json");
            File.WriteAllText(neighbor, "protected adjacent source");
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(path, source));
            Assert.Equal("protected adjacent source", File.ReadAllText(neighbor));
            Assert.False(Directory.Exists(Path.Combine(source, "images")));
            Assert.False(File.Exists(Path.Combine(source, "level_metadata.bin")));
            Assert.Equal(fixture.Resource, File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void MalformedLaterSceneOrCancellation_WritesNothing()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletSceneFixture.Create();
            fixture.WriteDirectory(source);
            fixture.Write8("instances", 2, 127);
            File.WriteAllBytes(Path.Combine(source, "l6.bin"), fixture.Resource);
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void AliasInLastLevel_IsRejectedBeforeEarlierArtifacts()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletSceneFixture.Create();
            fixture.WriteDirectory(source);
            var collision = Path.Combine(output, "level_06", "scene.json");
            Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
            File.WriteAllBytes(collision, fixture.Resource);
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output));
            Assert.Equal(fixture.Resource, File.ReadAllBytes(collision));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.False(Directory.Exists(Path.Combine(output, "level_00")));
        });
    }

    private static void InDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-gamemidlet-scene-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}