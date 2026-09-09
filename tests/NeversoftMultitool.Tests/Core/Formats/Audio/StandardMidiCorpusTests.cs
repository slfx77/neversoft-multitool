using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class StandardMidiCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All954OriginalLocationsMatchEveryIndependentlyTimedEventIn51DistinctStreams()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var packages = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(v => v.GetProperty("status").GetString() == "imported")
            .ToDictionary(v => v.GetProperty("sha256").GetString()!, v => v.GetProperty("outputPath").GetString()!);
        using var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MobileMidi.json")));
        Assert.Equal(51, golden.RootElement.GetArrayLength());
        var validated = new HashSet<string>();
        var graphs = new Dictionary<string, ThawGraphBundleFile>();
        var locations = 0;
        foreach (var expected in golden.RootElement.EnumerateArray())
        {
            foreach (var source in expected.GetProperty("locations").EnumerateArray())
            {
                locations++;
                var package = source.GetProperty("package").GetString()!;
                var directory = Path.Combine(root, packages[package]);
                var original = Path.Combine(directory, "original.jar");
                if (validated.Add(package))
                {
                    Assert.Equal(package, Hash(File.ReadAllBytes(original)));
                }

                var member = source.GetProperty("member").GetString()!;
                byte[] raw;
                if (member.StartsWith("graph:", StringComparison.Ordinal))
                {
                    if (!graphs.TryGetValue(package, out var bundle))
                    {
                        using var jar = ZipFile.OpenRead(original);
                        foreach (var entry in jar.Entries.Where(e => !e.FullName.EndsWith('/')))
                        {
                            using var encoded = entry.Open();
                            using var bytes = new MemoryStream();
                            encoded.CopyTo(bytes);
                            Assert.Equal(bytes.ToArray(),
                                File.ReadAllBytes(Path.Combine(directory, "Contents", entry.FullName)));
                        }

                        bundle = ThawGraphBundleFile.Parse(
                            JamdatArchive.ReadData(Path.Combine(directory, "Contents", "game.0")),
                            File.ReadAllBytes(Path.Combine(directory, "Contents", "i.class")));
                        graphs.Add(package, bundle);
                    }

                    var match = Regex.Match(member, @"^graph:(\d+)/node:(\d+)@(\d+)$");
                    Assert.True(match.Success);
                    var node = bundle.Graphs[int.Parse(match.Groups[1].Value)].Nodes[int.Parse(match.Groups[2].Value)];
                    Assert.Equal(int.Parse(match.Groups[3].Value), node.Offset);
                    Assert.Equal(12, node.Type);
                    raw = node.Bytes!;
                }
                else
                {
                    using var jar = ArchiveFileSystem.TryOpen(original);
                    Assert.NotNull(jar);
                    var marker = member.IndexOf("#id=", StringComparison.Ordinal);
                    var name = marker < 0 ? member : member[..marker];
                    var entry = Assert.Single(jar.Entries, e => e.FullName == name);
                    if (marker < 0)
                    {
                        raw = jar.ReadEntry(entry);
                    }
                    else
                    {
                        var match = Regex.Match(member[marker..], @"^#id=(\d+)@(\d+)$");
                        Assert.True(match.Success);
                        var id = int.Parse(match.Groups[1].Value);
                        using var nested = jar.TryOpenNested(entry);
                        Assert.NotNull(nested);
                        var resource = Assert.Single(nested.Entries, e =>
                            e.Name.StartsWith($"resource_{id:D3}_", StringComparison.Ordinal));
                        Assert.Equal(int.Parse(match.Groups[2].Value), resource.Offset);
                        raw = nested.ReadEntry(resource);
                    }
                }

                Assert.Equal(expected.GetProperty("bytes").GetInt32(), raw.Length);
                Assert.Equal(expected.GetProperty("sha256").GetString(), Hash(raw));
                var file = StandardMidiFile.Parse(raw);
                Assert.Equal(expected.GetProperty("format").GetInt32(), file.Format);
                Assert.Equal(expected.GetProperty("division").GetInt32(), file.Division);
                Assert.Equal(expected.GetProperty("trackCount").GetInt32(), file.Tracks.Count);
                Assert.Equal(expected.GetProperty("eventCount").GetInt32(), file.Tracks.Sum(t => t.Events.Count));
                Assert.False(file.HasNonConductorTempo);
                Assert.Empty(file.OtherChunks);
                Assert.Empty(file.HeaderExtension);
                Assert.Equal(expected.GetProperty("eventDigest").GetString(), EventDigest(file));
                Assert.Equal(expected.GetProperty("durationsSeconds").EnumerateArray()
                        .Select(e => new StandardMidiFile.Time(e[0].GetInt64(), e[1].GetInt64())),
                    file.Timelines.Select(t => t.Duration));
            }
        }

        Assert.Equal(954, locations);
    }

    private static string EventDigest(StandardMidiFile file)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        foreach (var track in file.Tracks)
        {
            writer.Write(track.Events.Count);
            foreach (var e in track.Events)
            {
                writer.Write(e.Track);
                writer.Write(e.Order);
                writer.Write(e.Delta);
                writer.Write(e.Tick);
                writer.Write(e.Offset);
                writer.Write(e.EncodedLength);
                writer.Write((int)e.Status);
                writer.Write(e.RunningStatus);
                writer.Write(e.MetaType);
                writer.Write(e.Seconds.Numerator);
                writer.Write(e.Seconds.Denominator);
                writer.Write(e.Payload.Length);
                writer.Write(e.Payload);
            }
        }

        return Hash(output.ToArray());
    }

    private static string Hash(byte[] raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }
}