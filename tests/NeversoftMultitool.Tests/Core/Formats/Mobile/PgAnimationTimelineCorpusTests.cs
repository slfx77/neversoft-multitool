using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgAnimationTimelineCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllOriginalGraphsAndClipDependenciesMatchEveryIndependentNativeMillisecond()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null || paths.GoldenFilesDir == null,
            "Imported PG corpus unavailable.");
        using var fixture =
            JsonDocument.Parse(
                File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgAnimationTimeline.json")));
        var root = fixture.RootElement;
        var expected = root.GetProperty("corpus").EnumerateArray()
            .ToDictionary(c => c.GetProperty("graphSha256").GetString()!);
        var referencePackages = expected.Values.Select(c => c.GetProperty("package").GetString()!).ToHashSet();
        var originals = new Dictionary<string, PgAnimationFile>();
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var packages = 0;
        foreach (var binding in root.GetProperty("bindings").EnumerateArray())
        {
            var package = binding.GetProperty("package").GetString()!;
            var namedPath = binding.GetProperty("path").GetString()!.Replace('\\', '/');
            Assert.StartsWith("Sample/Builds/", namedPath);
            var relative = namedPath["Sample/Builds/".Length..];
            var source = Path.Combine(paths.SampleBuildsDir!, relative);
            Assert.Equal(package, Hash(File.ReadAllBytes(source)));
            var file = PgAnimationFile.Read(source, TestContext.Current.CancellationToken);
            Assert.Equal(package, file.Body.Data.Package);
            var resource = binding.GetProperty("resource");
            Assert.Equal(resource.GetProperty("id").GetInt32(), file.Resource.ResourceId);
            Assert.Equal(resource.GetProperty("archive").GetString(), file.Resource.Archive);
            Assert.Equal(resource.GetProperty("offset").GetInt64(), file.Resource.ArchiveOffset);
            Assert.Equal(resource.GetProperty("length").GetInt32(), file.Resource.Length);
            Assert.Equal(resource.GetProperty("sha256").GetString(), file.Resource.Sha256);
            var selected = expected[file.Resource.Sha256];
            Equal(selected.GetProperty("graph"), file.Graph, options);
            Equal(selected.GetProperty("clipOffsets"), file.Body.Data.ClipOffsets, options);
            Equal(selected.GetProperty("clips"), file.Body.Data.Clips, options);
            if (referencePackages.Contains(package))
            {
                originals.Add(package, file);
            }

            packages++;
        }

        var cases = 0;
        var states = 0;
        var nodes = 0;
        foreach (var corpus in expected.Values)
        {
            var file = originals[corpus.GetProperty("package").GetString()!];
            foreach (var placement in corpus.GetProperty("placements").EnumerateArray())
            {
                var node = file.Graph.Nodes[placement.GetProperty("node").GetInt32()];
                Assert.Equal((placement.GetProperty("action").GetInt32(), placement.GetProperty("nativeX").GetInt32(),
                        placement.GetProperty("nativeY").GetInt32(), placement.GetProperty("mirror").GetBoolean()),
                    (node.Action, node.X * 10, node.Y * 10, node.MirrorCode != 0));
                nodes++;
            }

            foreach (var selected in corpus.GetProperty("cases").EnumerateArray())
            {
                var action = selected.GetProperty("actionIndex").GetInt32();
                var speed = selected.GetProperty("speed").GetInt32();
                // The source authors a few unused ordinary actions. Their timing
                // fixture uses an explicit zero-origin node, not an invented
                // claim that a gameplay route selects those action records.
                var graph = file.Graph with
                {
                    Nodes = [new PgAnimationNode(0, 0, "", 0, 0, [0, 0, action, 0, 0, 0, 0, 0], 0, 0, action, 0, 0, 0)],
                    Areas = [new PgAnimationArea(0, 0, "", 0, 0, 1, 0, [0, 1, 0, 0])]
                };
                foreach (var field in new[] { "samples", "sparseSamples" })
                {
                    var samples = selected.GetProperty(field).EnumerateArray().ToArray();
                    var timeline = PgAnimationTimeline.Create(graph, file.Body.Data, 0, 0, speed,
                        samples.Select(s => s.GetProperty("elapsedMilliseconds").GetInt32()).ToArray(),
                        TestContext.Current.CancellationToken);
                    Assert.Equal(selected.GetProperty("actionDuration").GetInt32(), timeline.ActionDuration);
                    Equal(selected.GetProperty("clips"), timeline.Clips, options);
                    for (var i = 0; i < samples.Length; i++)
                    {
                        var actual = Values(timeline.Samples[i]);
                        Assert.Equal(samples[i].EnumerateObject().Select(p => p.Value.GetInt32()), actual);
                        Assert.Equal((timeline.Samples[i].MotionX, timeline.Samples[i].MotionY),
                            (timeline.Samples[i].PlayerX, timeline.Samples[i].PlayerY));
                    }
                }

                var count = selected.GetProperty("denseSampleCount").GetInt32();
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var encoded = new byte[44];
                // Both supplied families have at most two clips; beginning a
                // later bounded chunk needs at most the native one advance.
                Assert.InRange(selected.GetProperty("clips").GetArrayLength(), 1, 2);
                for (var start = 0; start < count; start += PgAnimationTimeline.MaximumSamples)
                {
                    var times = Enumerable.Range(start, Math.Min(PgAnimationTimeline.MaximumSamples, count - start))
                        .ToArray();
                    var timeline = PgAnimationTimeline.Create(graph, file.Body.Data, 0, 0, speed, times,
                        TestContext.Current.CancellationToken);
                    foreach (var sample in timeline.Samples)
                    {
                        var values = Values(sample);
                        for (var j = 0; j < values.Length; j++)
                        {
                            BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(j * 4), values[j]);
                        }

                        digest.AppendData(encoded);
                        states++;
                    }
                }

                Assert.Equal(selected.GetProperty("denseSha256").GetString(),
                    Convert.ToHexStringLower(digest.GetHashAndReset()));
                cases++;
            }
        }

        Assert.Equal((76, 635, 1343234, 1555), (packages, cases, states, nodes));
    }

    private static int[] Values(PgAnimationSample sample)
    {
        return
        [
            sample.ElapsedMilliseconds, sample.ActionDuration, sample.ClipOrdinal, sample.ClipId, sample.ClipStart,
            sample.ClipEnd, sample.RequestedPhase, sample.NormalizedPhase, sample.MotionPhase, sample.MotionX,
            sample.MotionY
        ];
    }

    private static void Equal<T>(JsonElement expected, T actual, JsonSerializerOptions options)
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()),
            JsonSerializer.SerializeToNode(actual, options)));
    }

    private static string Hash(byte[] raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }
}