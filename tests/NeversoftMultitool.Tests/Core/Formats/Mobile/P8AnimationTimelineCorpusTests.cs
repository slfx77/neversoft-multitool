using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8AnimationTimelineCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryMillisecondOfAllEightOriginalPathsMatchesIndependentTimingAndPlacement()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null || paths.GoldenFilesDir == null,
            "Imported P8 corpus unavailable.");
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "P8AnimationTimeline.json")));
        var packages = Packages();
        var parsed = new Dictionary<string, P8PoseFile>();
        var expectedPaths = golden.RootElement.GetProperty("paths").EnumerateArray()
            .ToDictionary(path => path.GetProperty("resourceSha256").GetString()!);
        var referencePackages = expectedPaths.Values.Select(path => path.GetProperty("referencePackage").GetString()!)
            .ToHashSet();
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var bindings = 0;
        var pathsChecked = 0;
        var segments = 0;
        var sampleCount = 0;
        var variantsChecked = 0;
        foreach (var variant in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var package = variant.GetProperty("packageSha256").GetString()!;
            Assert.Equal(package, Hash(File.ReadAllBytes(packages[package])));
            var file = P8PoseFile.Read(packages[package], TestContext.Current.CancellationToken);
            if (referencePackages.Contains(package))
            {
                parsed.Add(package, file);
            }

            Assert.Equal(variant.GetProperty("classSha256").GetString(), file.Profile!.ClassSha256);
            foreach (var binding in variant.GetProperty("bindings").EnumerateArray())
            {
                var expected = binding.GetProperty("resource");
                var id = expected.GetProperty("id").GetInt32();
                var actual = file.Data.Resources.Single(resource => resource.Id == id);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()),
                    JsonSerializer.SerializeToNode(actual, jsonOptions)));
                var path = expectedPaths[actual.Sha256];
                var level = file.Data.Levels.Single(level => level.Index == binding.GetProperty("level").GetInt32());
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(path.GetProperty("resolvedLevel").GetRawText()),
                    JsonSerializer.SerializeToNode(level with { ResourceId = 0 }, jsonOptions)));
                var used = level.Strips.SelectMany(strip => strip.Segments).Where(segment => segment.Kind >= 3)
                    .Select(segment => segment.Kind).Distinct().Order();
                var dependencies = used.Select(kind =>
                {
                    var reference = file.Data.ClipReferences.Single(reference => reference.Id == kind);
                    return new
                    {
                        reference,
                        clip = file.Data.Clips.Single(clip => clip.Offset == reference.ClipOffset)
                    };
                }).ToArray();
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(path.GetProperty("resolvedClips").GetRawText()),
                    JsonSerializer.SerializeToNode(dependencies, jsonOptions)));
                bindings++;
            }

            variantsChecked++;
        }

        foreach (var path in golden.RootElement.GetProperty("paths").EnumerateArray())
        {
            var file = parsed[path.GetProperty("referencePackage").GetString()!];
            var level = path.GetProperty("level").GetInt32();
            var resource = file.Data.Resources.Single(resource =>
                resource.Sha256 == path.GetProperty("resourceSha256").GetString());
            Assert.Equal(path.GetProperty("originalHex").GetString(), Convert.ToHexStringLower(resource.Bytes));
            foreach (var selected in path.GetProperty("segments").EnumerateArray())
            {
                var strip = selected.GetProperty("strip").GetInt32();
                var index = selected.GetProperty("segmentIndex").GetInt32();
                var expected = selected.GetProperty("samples").EnumerateArray().ToArray();
                var timeline = P8AnimationTimeline.Create(file.Data, level, strip, index,
                    expected.Select(sample => sample.GetProperty("elapsedMilliseconds").GetInt32()).ToArray(),
                    TestContext.Current.CancellationToken);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(selected.GetProperty("segment").GetRawText()),
                    JsonSerializer.SerializeToNode(timeline.Segment, jsonOptions)));
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(selected.GetProperty("samples").GetRawText()),
                    JsonSerializer.SerializeToNode(timeline.Samples, jsonOptions)));
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var count = 0;
                var encoded = new byte[32];
                for (var start = 0;
                     start <= timeline.Segment.DurationMilliseconds;
                     start += P8AnimationTimeline.MaximumSamples)
                {
                    var times = Enumerable.Range(start,
                            Math.Min(P8AnimationTimeline.MaximumSamples,
                                timeline.Segment.DurationMilliseconds + 1 - start))
                        .ToArray();
                    foreach (var sample in P8AnimationTimeline.Create(file.Data, level, strip, index, times,
                                 TestContext.Current.CancellationToken).Samples)
                    {
                        int[] values =
                        [
                            sample.ElapsedMilliseconds, sample.PathMilliseconds, sample.UnwrappedPhase,
                            sample.RequestedPhase,
                            sample.NormalizedPhase, sample.PlayerX, sample.PlayerY, sample.Mirror ? 1 : 0
                        ];
                        for (var i = 0; i < values.Length; i++)
                        {
                            BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(i * 4), values[i]);
                        }

                        digest.AppendData(encoded);
                        count++;
                    }
                }

                Assert.Equal(selected.GetProperty("completeMillisecondSamples").GetInt32(), count);
                Assert.Equal(selected.GetProperty("completeMillisecondSha256").GetString(),
                    Convert.ToHexStringLower(digest.GetHashAndReset()));
                sampleCount += count;
                segments++;
            }

            foreach (var excluded in path.GetProperty("runtimeSegments").EnumerateArray())
            {
                Assert.Throws<InvalidDataException>(() => P8AnimationTimeline.Create(file.Data, level,
                    excluded.GetProperty("strip").GetInt32(), excluded.GetProperty("segmentIndex").GetInt32(), [0]));
            }

            pathsChecked++;
        }

        // Five bindings per package; the eight reference paths and their timing are golden-internal.
        Assert.Equal(variantsChecked * 5, bindings);
        Assert.Equal((8, 1107, 824807), (pathsChecked, segments, sampleCount));
    }

    private Dictionary<string, string> Packages()
    {
        using var catalog =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.SampleBuildsDir!, "mobile-catalog.json")));
        return catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(row => row.GetProperty("status").GetString() == "imported" &&
                          row.GetProperty("title").GetProperty("id").GetString() == "thp8-j2me")
            .ToDictionary(row => row.GetProperty("sha256").GetString()!,
                row => MobileCorpus.PackageIn(Path.Combine(paths.SampleBuildsDir!, row.GetProperty("outputPath").GetString()!)));
    }

    private static string Hash(byte[] raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }
}