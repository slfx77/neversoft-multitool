using System.Text.Json;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafMetadataCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void CompleteOriginalFieldsVoicesEventsAndScheduledProvenanceMatchIndependentGolden()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobileSmafMetadata.json")));
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var events = 0;
        var voices = 0;
        var commands = 0;
        foreach (var row in golden.RootElement.GetProperty("scores").EnumerateArray())
        {
            var id = row.GetProperty("resource").GetInt32();
            var file = SmafFile.Parse(SmafCorpusTests.ReadOriginal(paths, id), TestContext.Current.CancellationToken);
            var timeline = SmafTimeline.Create(file, TestContext.Current.CancellationToken);
            SameJson(row.GetProperty("file"), JsonSerializer.SerializeToElement(file, options), $"resource{id}.file");
            SameJson(row.GetProperty("timeline"), JsonSerializer.SerializeToElement(timeline, options),
                $"resource{id}.timeline");
            events += file.Tracks.Sum(t => t.Events.Count);
            voices += file.Voices.Count;
            commands += timeline.Commands.Count;
        }

        Assert.Equal(49, voices);
        Assert.Equal(4711, commands);
        Assert.Equal(3202, events);
    }

    private static void SameJson(JsonElement expected, JsonElement actual, string path)
    {
        Assert.True(expected.ValueKind == actual.ValueKind, $"{path}: JSON kind mismatch.");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Select(p => p.Name).Order(),
                    actual.EnumerateObject().Select(p => p.Name).Order());
                foreach (var p in expected.EnumerateObject())
                {
                    SameJson(p.Value, actual.GetProperty(p.Name), path + "." + p.Name);
                }

                break;
            case JsonValueKind.Array:
                Assert.True(expected.GetArrayLength() == actual.GetArrayLength(), $"{path}: array length mismatch.");
                for (var i = 0; i < expected.GetArrayLength(); i++)
                {
                    SameJson(expected[i], actual[i], $"{path}[{i}]");
                }

                break;
            case JsonValueKind.String:
                Assert.True(expected.GetString() == actual.GetString(), $"{path}: string mismatch.");
                break;
            default:
                Assert.True(expected.GetRawText() == actual.GetRawText(),
                    $"{path}: expected {expected.GetRawText()}, actual {actual.GetRawText()}.");
                break;
        }
    }
}