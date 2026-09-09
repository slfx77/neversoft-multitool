using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThugGameMidletCommandTests
{
    [Fact]
    public void Export_PreservesSourcesMetadataAndProducesDirectionalManifest()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletFixture.Create();
            fixture.WriteDirectory(source);
            var before = Directory.GetFiles(source).ToDictionary(path => path, File.ReadAllBytes);
            Assert.Equal(0, ThugGameMidletCommand.Execute(source, output));
            foreach (var (path, bytes) in before)
            {
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }

            Assert.Equal(fixture.Png,
                File.ReadAllBytes(Path.Combine(output, "level_00_resources", "image_001_s1moto.png")));
            Assert.Equal(ThugGameMidletFile.Parse(fixture.Resource).Metadata,
                File.ReadAllBytes(Path.Combine(output, "level_00_resources", "level_metadata.bin")));
            using var manifest =
                JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "animations", "animation_029",
                    "animation.json")));
            Assert.Equal(-1, manifest.RootElement.GetProperty("animation").GetProperty("facing").GetInt32());
            Assert.Equal(2, manifest.RootElement.GetProperty("animation").GetProperty("steps").GetArrayLength());
            Assert.Contains("FPS are unresolved", manifest.RootElement.GetProperty("timing").GetString());
        });
    }

    [Fact]
    public void InvalidLaterResourceOrCancelledOperation_WritesNothing()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            GameMidletFixture.Create().WriteDirectory(source);
            File.WriteAllBytes(Path.Combine(source, "l6.bin"), [0]);
            Assert.Equal(1, ThugGameMidletCommand.Execute(source, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, ThugGameMidletCommand.Execute("missing", output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void LaterOutputAlias_IsRejectedBeforeAnyArtifactIsInstalled()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            GameMidletFixture.Create().WriteDirectory(source);
            Directory.CreateDirectory(output);
            var bytes = File.ReadAllBytes(Path.Combine(source, "s.seq"));
            File.WriteAllBytes(Path.Combine(output, "sprites.json"), bytes);
            Assert.Equal(1, ThugGameMidletCommand.Execute(source, output));
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, "sprites.json")));
            Assert.Single(Directory.GetFiles(output));
            Assert.Empty(Directory.GetDirectories(output));
        });
    }

    [Fact]
    public void ResourceNames_CannotEscapeTheOutputDirectory()
    {
        var record = new ThugGameMidletResource(7, 0, "../../C:\\escape", 1, 0, 0, 0, 0, 0, null, null, null);
        var name = ThugGameMidletCommand.ResourceName(record);
        Assert.Equal("image_007_______C__escape.png", name);
        Assert.Equal(name, Path.GetFileName(name));
    }

    [Fact]
    public void ExcessiveAggregateAnimationExport_IsRejectedBeforeWriting()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "export");
            var fixture = GameMidletFixture.Create();
            // Every program is individually valid and small, but 58 copies
            // would request 8294 images. Bound the complete output workload.
            fixture.Seq = GameMidletFixture.Sequence(58, [.. Enumerable.Repeat((short)0, 143), -143]);
            fixture.WriteDirectory(source);
            Assert.Equal(1, ThugGameMidletCommand.Execute(source, output));
            Assert.False(Directory.Exists(output));
        });
    }

    private static void InDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-thug-gamemidlet-" + Guid.NewGuid().ToString("N"));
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