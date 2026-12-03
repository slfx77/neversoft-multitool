using System.CommandLine;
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

    [Fact]
    public void EventsOnlyWritesTheSelectedLevelWithAuthoredRouteChoices()
    {
        var resources = P8SceneFileTests.Fixture();
        resources[76] =
        [
            ..resources[76],
            4, 0, 1, 2, 2, 3, 0,
            4, 0, 2, 3, 14, (byte)'E', (byte)':', 1, 1, (byte)'/', (byte)'M', (byte)':',
            2, 2, (byte)'/', (byte)'H', (byte)':', 4, 3,
            5, 0, 3, 1, 0, 9,
            4, 0, 4, 0, 1, 255
        ];
        resources[76][11] = checked((byte)resources[76].Length);
        WithJar((input, output) =>
        {
            var command = P8SceneCommand.Create();
            Assert.Equal(0, command.Parse([input, "-o", output, "--level", "0", "--events-only"]).Invoke());
            var path = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal("route-events.json", Path.GetFileName(path));
            using var report = JsonDocument.Parse(File.ReadAllText(path));
            var level = Assert.Single(report.RootElement.GetProperty("levels").EnumerateArray());
            Assert.Equal(76, level.GetProperty("resourceId").GetInt32());
            var strip = Assert.Single(level.GetProperty("strips").EnumerateArray());
            var events = strip.GetProperty("events");
            Assert.Equal(4, events.GetArrayLength());
            var first = events[0].GetProperty("source");
            Assert.Equal(20, first.GetProperty("offset").GetInt32());
            Assert.Equal(50, first.GetProperty("startDistance").GetInt32());
            Assert.Equal(100, first.GetProperty("length").GetInt32());
            Assert.Equal("020300", first.GetProperty("payloadHex").GetString());
            var shared = Assert.Single(events[0].GetProperty("choices").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, shared.GetProperty("selector").ValueKind);
            Assert.Equal([0, 1],
                shared.GetProperty("setBits").EnumerateArray().Select(item => item.GetInt32()).ToArray());
            var variants = events[1].GetProperty("choices");
            Assert.Equal(["E", "M", "H"],
                variants.EnumerateArray().Select(item => item.GetProperty("selector").GetString()).ToArray());
            Assert.Equal(3, variants[2].GetProperty("routeByte").GetInt32());
            Assert.Equal(450, events[2].GetProperty("destinationDistance").GetInt32());
            Assert.False(events[3].TryGetProperty("choices", out _));
            Assert.Equal("01ff", events[3].GetProperty("source").GetProperty("payloadHex").GetString());
        }, resources);
    }

    [Fact]
    public void EventReportRejectsAConflictingCropAndAnAliasedDestination()
    {
        WithJar((input, output) =>
        {
            Assert.Equal(1, P8SceneCommand.Execute(input, output, width: 128, height: 160, eventsOnly: true));
            Assert.False(Directory.Exists(output));
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "route-events.json");
            File.Copy(input, destination);
            var before = File.ReadAllBytes(input);
            Assert.Equal(1, P8SceneCommand.Execute(input, output, eventsOnly: true));
            Assert.Equal(before, File.ReadAllBytes(destination));
        });
    }

    private static void WithJar([JetBrains.Annotations.InstantHandle] Action<string, string> test,
        Dictionary<int, byte[]>? resources = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "p8-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, resources ?? P8SceneFileTests.Fixture());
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
