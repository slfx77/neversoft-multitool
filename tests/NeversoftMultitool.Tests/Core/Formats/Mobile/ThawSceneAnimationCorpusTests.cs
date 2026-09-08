using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawSceneAnimationCorpusTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("1.2.67", 5, 49, 15)]
    [InlineData("1.0.83", 0, 12, 3)]
    public void EverySceneClockActionAndDistinctTimedView_MatchesIndependentSourceReference(string profile, int actions,
        int samples, int views)
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds == null || !File.Exists(Path.Combine(builds, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(builds!, "mobile-catalog.json")));
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawSceneAnimation.json")));
        var expected = Assert.Single(golden.RootElement.EnumerateArray()
            .Where(item => item.GetProperty("profile").GetString() == profile));
        var directory = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me")
            .Select(item => Path.Combine(builds!, item.GetProperty("outputPath").GetString()!, "Contents"))
            .First(item => Hash(File.ReadAllBytes(Path.Combine(item, "i.class"))) ==
                           expected.GetProperty("loaderSha256").GetString());
        var originalHashes = Directory.GetFiles(directory)
            .ToDictionary(item => Path.GetFileName(item), item => Hash(File.ReadAllBytes(item)));
        var joined = JamdatArchive.ReadData(Path.Combine(directory, "game.0"));
        Assert.Equal(expected.GetProperty("joinedSha256").GetString(), Hash(joined));
        var bundle = ThawGraphBundleFile.Parse(joined, File.ReadAllBytes(Path.Combine(directory, "i.class")));
        var file = ThawSceneAnimationFile.Parse(bundle);
        Assert.Equal(actions, file.Clocks.Sum(clock => clock.Actions.Count));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetProperty("model").GetRawText()),
                JsonSerializer.SerializeToNode(file, ThawSceneJsonContext.Default.ThawSceneAnimationFile)),
            "Complete scene clocks, ordered actions and tables");
        Assert.Equal(samples, expected.GetProperty("samples").GetArrayLength());
        var cache = new Dictionary<string, (string Pixels, string Metadata)>();
        foreach (var item in expected.GetProperty("samples").EnumerateArray())
        {
            var member = item.GetProperty("memberIndex").GetInt32();
            var time = item.GetProperty("milliseconds").GetInt32();
            var sample = file.Sample(member, time);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(item.GetProperty("sample").GetRawText()),
                    JsonSerializer.SerializeToNode(sample, ThawSceneJsonContext.Default.ThawSceneClockSample)),
                $"Scene {member} at {time} ms");
            var key = member + ":" + string.Join(',', sample.Actions.Select(action => action.Frame.Index));
            if (!cache.TryGetValue(key, out var rendered))
            {
                var view = file.Render(member, time).View;
                rendered = (Hash(view.Pixels), ThawArtCorpusTests.MetadataDigest(view));
                cache.Add(key, rendered);
            }

            Assert.Equal(item.GetProperty("rgbaSha256").GetString(), rendered.Pixels);
            Assert.Equal(item.GetProperty("metadataSha256").GetString(), rendered.Metadata);
        }

        Assert.Equal(views, cache.Count);
        foreach (var item in Directory.GetFiles(directory))
            Assert.Equal(originalHashes[Path.GetFileName(item)], Hash(File.ReadAllBytes(item)));
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}