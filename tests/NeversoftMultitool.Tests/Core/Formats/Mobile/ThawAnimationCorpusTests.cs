using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawAnimationCorpusTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("1.2.67", 37, 14)]
    [InlineData("1.0.83", 32, 7)]
    public void EveryTableBindingAndAuthoredPose_MatchesIndependentNativeReference(string profile, int tableCount,
        int actionCount)
    {
        using var goldens =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawAnimation.json")));
        var golden = Assert.Single(goldens.RootElement.EnumerateArray()
, item => item.GetProperty("profile").GetString() == profile);
        var directory = FindDirectory(golden.GetProperty("loaderSha256").GetString()!,
            golden.GetProperty("joinedSha256").GetString()!,
            golden.GetProperty("callerSha256").GetProperty("THAW.class").GetString()!);
        var originalHashes = Directory.GetFiles(directory)
            .ToDictionary(item => Path.GetFileName(item), item => Hash(File.ReadAllBytes(item)));
        var joined = JamdatArchive.ReadData(Path.Combine(directory, "game.0"));
        Assert.Equal(golden.GetProperty("joinedSha256").GetString(), Hash(joined));
        var bundle = ThawGraphBundleFile.Parse(joined, File.ReadAllBytes(Path.Combine(directory, "i.class")));
        var animations = ThawAnimationFile.Parse(bundle);
        Assert.Equal(tableCount, animations.Tables.Count);
        Assert.Equal(actionCount, animations.Actions.Count);
        Assert.Equal(32, animations.SkaterSequences.Count);
        Assert.Equal(7, animations.SkaterParts.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(golden.GetProperty("animation").GetRawText()),
                JsonSerializer.SerializeToNode(animations, ThawAnimationJsonContext.Default.ThawAnimationFile)),
            "Complete table/channel/action/root/frame-bank metadata");
        var callerHashes = ThawAnimationCommand.ReadAuditedSources(directory, profile);
        Assert.Equal(4, callerHashes.Count);
        foreach (var item in golden.GetProperty("callerSha256").EnumerateObject())
        {
            Assert.Equal(item.Value.GetString(), callerHashes[item.Name]);
        }

        // Authored key boundaries, signed times and loops are checked independently
        // of the parser: all corpus channels use integer step selection.
        foreach (var table in animations.Tables)
        {
            Assert.Equal(0, table.Interpolation);
            Assert.Equal(0, table.FractionalBits);
            var times = table.KeyMilliseconds.SelectMany(time => new[] { time - 1, time, time + 1 })
                .Concat([int.MinValue, int.MaxValue, -1, table.PeriodMilliseconds]).Distinct();
            foreach (var time in times)
            {
                var position = time;
                if (table.PeriodMilliseconds != 0)
                {
                    position = (int)(((long)time % table.PeriodMilliseconds + table.PeriodMilliseconds) %
                                     table.PeriodMilliseconds);
                }

                var key = Enumerable.Range(0, table.KeyMilliseconds.Count)
                    .LastOrDefault(index => table.KeyMilliseconds[index] <= position, -1);
                if (key < 0)
                {
                    key = table.PeriodMilliseconds == 0 ? 0 : table.KeyMilliseconds.Count - 1;
                }

                foreach (var channel in table.Channels)
                {
                    var sample = table.Sample(channel.Index, time);
                    Assert.Equal(position, sample.PeriodMillisecondsPosition);
                    Assert.Equal(key, sample.KeyIndex);
                    Assert.Equal(key, sample.NextKeyIndex);
                    Assert.Equal(channel.KeyValues[key], sample.Values);
                    Assert.Equal(channel.KeyValues[key].Select(value => value << 16), sample.FixedPointValues);
                }
            }
        }

        Assert.Equal(564, golden.GetProperty("poses").GetArrayLength());
        var budget = new ThawSkaterRenderBudget();
        foreach (var expected in golden.GetProperty("poses").EnumerateArray())
        {
            var pose = ThawSkaterRenderer.Render(animations, expected.GetProperty("sequenceIndex").GetInt32(),
                expected.GetProperty("milliseconds").GetInt32(), expected.GetProperty("positiveDirection").GetBoolean(),
                budget);
            Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(pose.Pixels));
            Assert.Equal(expected.GetProperty("metadataSha256").GetString(), MetadataDigest(pose));
        }

        foreach (var item in Directory.GetFiles(directory))
        {
            Assert.Equal(originalHashes[Path.GetFileName(item)], Hash(File.ReadAllBytes(item)));
        }
    }

    [CorpusTheory]
    [InlineData("h.class", "unknown")]
    [InlineData("a.class", "unknown")]
    [InlineData("k.class", "unknown")]
    [InlineData("THAW.class", "unknown")]
    [InlineData("k.class", "oversized")]
    [InlineData("THAW.class", "missing")]
    public void UnverifiedAnimationCaller_FailsBeforeAnyOutput(string caller, string change)
    {
        var original = FindDirectory("01bde93501fb395c1a2278bcbc06240e409703350754be6bbd12b5d4550b632b");
        var root = Path.Combine(Path.GetTempPath(), "nmt-thaw-animation-caller-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            foreach (var item in Directory.GetFiles(original))
            {
                File.Copy(item, Path.Combine(source, Path.GetFileName(item)));
            }

            var changed = Path.Combine(source, caller);
            if (change == "missing")
            {
                File.Delete(changed);
            }
            else if (change == "oversized")
            {
                using var stream = File.Create(changed);
                stream.SetLength(1024 * 1024 + 1);
            }
            else
            {
                File.WriteAllBytes(changed, [0, 1, 2]);
            }

            var before = Directory.GetFiles(source)
                .ToDictionary(item => Path.GetFileName(item), item => Hash(File.ReadAllBytes(item)));
            var output = Path.Combine(root, "output");
            Assert.Equal(1, ThawAnimationCommand.Execute(Path.Combine(source, "game.0"), output, 0, 0));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, ThawSceneCommand.Execute(Path.Combine(source, "game.0"), output, milliseconds: 0));
            Assert.False(Directory.Exists(output));
            foreach (var item in Directory.GetFiles(source))
            {
                Assert.Equal(before[Path.GetFileName(item)], Hash(File.ReadAllBytes(item)));
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [CorpusFact]
    public void AllCataloguedPackages_MatchTheirAuditedAnimationCallersIncludingMotorolaMainClass()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var packages = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me").ToArray();
        Assert.Equal(7, packages.Length);
        var mains = new HashSet<string>();
        foreach (var package in packages)
        {
            var directory = Path.Combine(root, package.GetProperty("outputPath").GetString()!, "Contents");
            var loader = Hash(File.ReadAllBytes(Path.Combine(directory, "i.class")));
            var profile = loader == "01bde93501fb395c1a2278bcbc06240e409703350754be6bbd12b5d4550b632b"
                ? "1.2.67"
                : "1.0.83";
            var callers = ThawAnimationCommand.ReadAuditedSources(directory, profile);
            Assert.Equal(4, callers.Count);
            mains.Add(callers["THAW.class"]);
        }

        Assert.Equal(4, mains.Count);
    }

    internal static string MetadataDigest(ThawSkaterPose pose)
    {
        using var stream = new MemoryStream();
        Integer(pose.SequenceIndex);
        Reference(pose.Table);
        Integer(pose.RequestedMilliseconds);
        Integer(pose.PeriodMillisecondsPosition);
        Integer(pose.PositiveDirection ? 1 : 0);
        Integer(pose.PeriodMilliseconds);
        Integer(pose.Width);
        Integer(pose.Height);
        Integer(pose.Draws.Count);
        foreach (var draw in pose.Draws)
        {
            Integer(draw.PartIndex);
            Reference(draw.Bank);
            Reference(draw.FrameTable);
            Reference(draw.Image);
            Reference(draw.Action);
            Integer(draw.TrackIndex);
            Integer(draw.KeyIndex);
            Integer(draw.NextKeyIndex);
            Integer(draw.SampledValue);
            Integer(draw.FixedPointValue);
            Integer(draw.FrameIndex);
            Rectangle(draw.SourceRectangle);
            Rectangle(draw.Destination);
            Integer(draw.LogicalWidth);
            Integer(draw.LogicalHeight);
        }

        return Hash(stream.ToArray());

        void Integer(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        void Reference(ThawGraphNodeBinding reference)
        {
            Integer(reference.MemberIndex);
            Integer(reference.NodeIndex);
        }

        void Rectangle(ThawSceneRectangle rectangle)
        {
            Integer(rectangle.X);
            Integer(rectangle.Y);
            Integer(rectangle.Width);
            Integer(rectangle.Height);
        }
    }

    private string FindDirectory(string loaderHash, string? joinedHash = null, string? thawClassHash = null)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        return catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me")
            .Select(item => Path.Combine(root, item.GetProperty("outputPath").GetString()!, "Contents"))
            .First(item => Hash(File.ReadAllBytes(Path.Combine(item, "i.class"))) == loaderHash &&
                           (joinedHash is null || Hash(JamdatArchive.ReadData(Path.Combine(item, "game.0"))) == joinedHash) &&
                           (thawClassHash is null || Hash(File.ReadAllBytes(Path.Combine(item, "THAW.class"))) == thawClassHash));
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
