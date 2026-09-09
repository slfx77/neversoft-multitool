using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThugGameMidletSceneRenderCommandTests
{
    [Fact]
    public void RenderOption_ExportsBoundedPngAndExplicitSnapshotManifestWithoutChangingSources()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            WriteFixture(source);
            var before = Directory.GetFiles(source).ToDictionary(path => path, File.ReadAllBytes);
            Assert.Equal(0, ThugGameMidletSceneCommand.Execute(Path.Combine(source, "l0.bin"), output, render: true));
            foreach (var (path, bytes) in before)
            {
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }

            var image = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "scene_view.png")));
            Assert.True(image.Success);
            Assert.Equal(128, image.Textures[0].Width);
            Assert.Equal(80, image.Textures[0].Height);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "scene_view.json")));
            Assert.Equal(40, manifest.RootElement.GetProperty("clipTop").GetInt32());
            Assert.Equal(120, manifest.RootElement.GetProperty("clipBottom").GetInt32());
            Assert.Equal(3, manifest.RootElement.GetProperty("visibleDraws").GetArrayLength());
            Assert.Contains("zero elapsed time", manifest.RootElement.GetProperty("snapshot").GetString());
            Assert.False(manifest.RootElement.TryGetProperty("pixels", out _));
            using var scene = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "scene.json")));
            Assert.Equal("scene_view.png", scene.RootElement.GetProperty("viewImageFile").GetString());
            Assert.Equal("scene_view.json", scene.RootElement.GetProperty("viewManifestFile").GetString());
        });
    }

    [Fact]
    public void LaterRenderedManifestAlias_IsRejectedBeforeAnyEarlierOutput()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            WriteFixture(source);
            var alias = Path.Combine(output, "level_06", "scene_view.json");
            Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
            var bytes = File.ReadAllBytes(Path.Combine(source, "s.seq"));
            File.WriteAllBytes(alias, bytes);
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output, render: true));
            Assert.Equal(bytes, File.ReadAllBytes(alias));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.False(Directory.Exists(Path.Combine(output, "level_00")));
        });
    }

    [Fact]
    public void MissingSpriteCompanionOrInvalidViewport_WritesNothing()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            WriteFixture(source);
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output, render: true, canvasHeight: 80));
            Assert.False(Directory.Exists(output));
            File.Delete(Path.Combine(source, "s.seq"));
            Assert.Equal(1, ThugGameMidletSceneCommand.Execute(source, output, render: true));
            Assert.False(Directory.Exists(output));
        });
    }

    private static void WriteFixture(string source)
    {
        var (scene, skater) = ThugGameMidletSceneRendererTests.ViewFixture();
        scene.WriteDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "s.box"), skater.Box);
        File.WriteAllBytes(Path.Combine(source, "s.seq"), skater.Seq);
    }

    private static void InDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-gamemidlet-render-" + Guid.NewGuid().ToString("N"));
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