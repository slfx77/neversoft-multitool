using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8PoseAssemblyCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All88SourcesMatchEveryIndependentMirroredAndUnmirroredComponentDecision()
    {
        using var golden = Golden();
        var packages = Packages();
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        long sampleCount = 0, decisions = 0, drawn = 0;
        foreach (var expected in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var package = expected.GetProperty("package").GetString()!;
            var file = P8PoseAssemblyFile.Read(packages[package]);
            Assert.Equal(expected.GetProperty("cacheMode").GetString(), file.Profile.CacheMode);
            Assert.Equal(13, file.Resources.Count);
            Assert.Equal(file.PoseProfile.ClassSha256, file.Profile.ClassSha256);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var samples = 0;
            var undefined = 0;
            foreach (var reference in file.Poses.ClipReferences)
            {
                var clip = file.Poses.Clips.Single(item => item.Offset == reference.ClipOffset);
                var phases = new SortedSet<int>(clip.Keys.Select(key => key.Phase)) { 0, 65535 };
                foreach (var pair in clip.Keys.Zip(clip.Keys.Skip(1)))
                {
                    if (pair.Second.Phase > pair.First.Phase)
                    {
                        phases.Add((pair.First.Phase + pair.Second.Phase) / 2);
                    }
                }

                foreach (var phase in phases)
                {
                    if (reference.Id == 28 && phase == 65535)
                    {
                        var error = Assert.Throws<InvalidDataException>(() =>
                            P8PoseAssemblyRenderer.Plan(file, new P8PoseRenderRequest(reference.Id, phase)));
                        Assert.Contains("zero denominator", error.Message);
                        undefined++;
                        continue;
                    }

                    foreach (var mirror in new[] { false, true })
                    {
                        var plan = P8PoseAssemblyRenderer.Plan(file,
                            new P8PoseRenderRequest(reference.Id, phase, mirror, true));
                        hash.AppendData(Canonical(reference.Id, phase, mirror, plan.Components));
                        hash.AppendData("\n"u8);
                        samples++;
                        decisions += plan.Components.Count;
                        drawn += plan.Components.Count(component => component.Orientation != null);
                    }
                }
            }

            Assert.Equal(1, undefined);
            Assert.Equal(1592, samples);
            sampleCount += samples;
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            Assert.Equal(expected.GetProperty("selectionSha256").GetString(), actual);
            hashes.Add(package, actual);
        }

        Assert.Equal(88, hashes.Count);
        Assert.Equal(140096, sampleCount);
        Assert.Equal(3642496, decisions);
        Assert.Equal(3184000, drawn);
        var aggregate = string.Join('\n', hashes.Select(pair => pair.Key + "\t" + pair.Value));
        Assert.Equal(golden.RootElement.GetProperty("selectionAggregate").GetString(),
            Hash(Encoding.UTF8.GetBytes(aggregate)));
    }

    [CorpusFact]
    public void All528NativeCropsMatchIndependentRgbaIncludingAllCacheStrategies()
    {
        using var golden = Golden();
        var packages = Packages();
        var count = 0;
        foreach (var expected in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var file = P8PoseAssemblyFile.Read(packages[expected.GetProperty("package").GetString()!]);
            foreach (var image in expected.GetProperty("pngs").EnumerateArray())
            {
                var request = new P8PoseRenderRequest(image.GetProperty("clipId").GetInt32(),
                    image.GetProperty("phase").GetInt32(),
                    image.GetProperty("mirror").GetBoolean(), true);
                var plan = P8PoseAssemblyRenderer.Plan(file, request);
                var rgba = P8PoseAssemblyRenderer.Render(plan);
                Assert.Equal((0, 0, file.Profile.ViewportWidth, file.Profile.ViewportHeight),
                    (plan.View.X, plan.View.Y, plan.View.Width, plan.View.Height));
                Assert.Equal(image.GetProperty("rgbaSha256").GetString(), Hash(rgba));
                count++;
            }
        }

        Assert.Equal(528, count);
    }

    internal static byte[] Canonical(int clip, int phase, bool mirror, IReadOnlyList<P8PoseComponentSelection> commands)
    {
        // Exact sorted-key schema emitted by the independent Python reference.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("clipId", clip);
            writer.WriteStartArray("commands");
            foreach (var command in commands)
            {
                writer.WriteStartObject();
                writer.WriteNumber("angle16", command.Angle16);
                writer.WriteNumber("bend", command.Bend);
                if (command.Orientation != null)
                {
                    writer.WriteNumber("cell", command.Cell!.Value);
                }

                writer.WriteStartArray("center");
                foreach (var value in command.Center)
                {
                    writer.WriteNumberValue(value);
                }

                writer.WriteEndArray();
                writer.WriteNumber("component", command.Component);
                writer.WriteNumber("extent", command.Extent);
                writer.WriteNumber("length", command.Length);
                writer.WriteNumber("metricError", command.MetricError);
                if (command.Orientation != null)
                {
                    writer.WriteNumber("orientation", command.Orientation.Value);
                }

                writer.WriteNumber("part", command.Part);
                if (command.Rotation is { } rotation)
                {
                    writer.WriteStartObject("rotation");
                    writer.WriteNumber("clockwiseDegrees", rotation.ClockwiseDegrees);
                    writer.WriteNumber("height", rotation.Height);
                    writer.WriteNumber("index", rotation.Index);
                    writer.WriteNumber("logicalHeight", rotation.LogicalHeight);
                    writer.WriteNumber("logicalWidth", rotation.LogicalWidth);
                    writer.WriteNumber("offsetX", rotation.OffsetX);
                    writer.WriteNumber("offsetY", rotation.OffsetY);
                    writer.WriteNumber("width", rotation.Width);
                    writer.WriteEndObject();
                }

                if (command.Variant is { } variant)
                {
                    writer.WriteNumber("variant", variant);
                }
                else
                {
                    writer.WriteNull("variant");
                }

                if (command.Orientation != null)
                {
                    writer.WriteNumber("x", command.X!.Value);
                    writer.WriteNumber("y", command.Y!.Value);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("mirror", mirror);
            writer.WriteNumber("phase", phase);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private JsonDocument Golden()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null || paths.GoldenFilesDir == null,
            "Imported mobile corpus unavailable.");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobileP8PoseAssembly.json")));
    }

    private Dictionary<string, string> Packages()
    {
        using var catalog =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.SampleBuildsDir!, "mobile-catalog.json")));
        return catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(row => row.GetProperty("status").GetString() == "imported" &&
                          row.GetProperty("title").GetProperty("id").GetString() == "thp8-j2me")
            .ToDictionary(row => row.GetProperty("sha256").GetString()!,
                row => Path.Combine(paths.SampleBuildsDir!, row.GetProperty("outputPath").GetString()!,
                    "original.jar"));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}