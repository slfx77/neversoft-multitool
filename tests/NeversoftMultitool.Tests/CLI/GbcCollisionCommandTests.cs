using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.CLI;

public sealed partial class GbcCollisionCommandTests(TestPaths paths)
{
    [Fact]
    public void ExplicitPlaneMarkerAndAnchorInspectionsMatchIndependentNativeGolden()
    {
        WithSource((root, input, original) =>
        {
            using var golden =
                JsonDocument.Parse(
                    File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3CollisionNative.json")));
            foreach (var id in new[] { "plane-3-mismatch", "marker-3d", "anchor-48-1-2d" })
            {
                var sample = golden.RootElement.GetProperty("controlled").EnumerateArray()
                    .Single(value => value.GetProperty("id").GetString() == id);
                var before = sample.GetProperty("input");
                var flags = sample.GetProperty("inputFlags");
                var options = new GbcCollisionCommand.Options(I(sample, "level"), I(before, "BC"), I(before, "DE"),
                    I(sample, "heightReductionD812"), I(sample, "activePlane"), I(flags, "D7CC"), I(flags, "D7CD"),
                    I(flags, "D7CE"), I(flags, "D7D1"));
                var output = Path.Combine(root, "export", id + ".json");
                Assert.Equal(0, GbcCollisionCommand.Execute(input, options, output));
                using var json = JsonDocument.Parse(File.ReadAllBytes(output));
                var actual = json.RootElement;
                Assert.Equal(GbcThps3LevelCatalog.SupportedSha256, actual.GetProperty("sourceSha256").GetString());
                Assert.Empty(actual.GetProperty("inputs").GetProperty("defaultedOptions").EnumerateArray());
                Assert.Contains("347E", actual.GetProperty("queryCoordinatePolicy").GetString());
                Assert.Contains("D812", actual.GetProperty("lookupCapPolicy").GetString());
                Assert.Contains("no movement", actual.GetProperty("scope").GetString());
                var query = actual.GetProperty("query");
                Assert.Equal(I(sample.GetProperty("rawReturn"), "HL"), I(query, "hl"));
                var source = sample.GetProperty("sourceCell");
                Assert.Equal(I(source, "sourceOffset"), I(query.GetProperty("dictionaryWordSource"), "romOffset"));
                Assert.Equal(I(source, "sourceAddress"), I(query.GetProperty("dictionaryWordSource"), "address"));
                Assert.Equal(I(source, "sourceBank"), I(query.GetProperty("dictionaryWordSource"), "bank"));
                var classified = actual.GetProperty("classification");
                var expected = sample.GetProperty("classified");
                Assert.Equal(I(expected, "A"), I(classified, "a"));
                Assert.Equal(I(expected, "F"), I(classified, "f"));
                foreach (var field in new[] { "D7CC", "D7CD", "D7CE", "D7D1" })
                    Assert.Equal(I(sample.GetProperty("classifiedFlags"), field),
                        I(classified.GetProperty("flags"), "d" + field[1..]));
                if (sample.GetProperty("kind").GetString() == "span")
                {
                    var anchor = actual.GetProperty("anchor");
                    var native = sample.GetProperty("returned");
                    Assert.Equal(I(native, "BC"), I(anchor, "bc"));
                    Assert.Equal(I(native, "DE"), I(anchor, "de"));
                    Assert.Equal(I(native, "A"), I(anchor, "a"));
                    Assert.Equal(I(native, "F"), I(anchor, "f"));
                    Assert.Equal(sample.GetProperty("nativeAnchorBytesHex").GetString(),
                        anchor.GetProperty("nativeAnchorBytesHex").GetString());
                }
                else Assert.Equal(JsonValueKind.Null, actual.GetProperty("anchor").ValueKind);
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void NeutralDefaultsAreRecordedAndUseTheFullInitialMapHeight()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export", "query.json");
            Assert.Equal(0, GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664), output));
            using var json = JsonDocument.Parse(File.ReadAllBytes(output));
            var result = json.RootElement;
            var options = result.GetProperty("inputs");
            Assert.Equal(6, options.GetProperty("defaultedOptions").GetArrayLength());
            Assert.Equal(0, I(options, "heightReductionD812"));
            Assert.Equal(0, I(options, "activePlaneD7D0"));
            Assert.Equal(799, I(result.GetProperty("query"), "maximumLookupY"));
            Assert.Equal(1, I(result.GetProperty("query"), "hl"));
            Assert.Equal(1, I(result.GetProperty("classification"), "a"));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SourceAndAdjacentOriginalOutputAliasesAreProtected()
    {
        WithSource((root, input, original) =>
        {
            Assert.Equal(1, GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664), input));
            var adjacent = Path.Combine(root, "notes.json");
            File.WriteAllBytes(adjacent, [2, 7, 1, 8]);
            Assert.Equal(1,
                GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664), adjacent));
            Assert.Equal(new byte[] { 2, 7, 1, 8 }, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void ConflictsAndInvalidStatePublishNothing()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export", "query.json");
            Directory.CreateDirectory(output);
            Assert.Equal(1, GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664), output));
            var invalidOutput = Path.Combine(root, "invalid", "query.json");
            Assert.Equal(1,
                GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664, 800), invalidOutput));
            Assert.Equal(1,
                GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664, ActivePlane: 256),
                    invalidOutput));
            Assert.Equal(1,
                GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(9, 0, 0), invalidOutput));
            Assert.Equal(1,
                GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, -1, 0), invalidOutput));
            Assert.False(Directory.Exists(Path.Combine(root, "invalid")));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "export"), "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void UnknownCartridgeAndCancellationLeaveNoInspection()
    {
        WithSource((root, input, original) =>
        {
            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            var output = Path.Combine(root, "export", "query.json");
            Assert.Equal(1, GbcCollisionCommand.Execute(input, new GbcCollisionCommand.Options(1, 2064, 664), output));
            Assert.False(Directory.Exists(Path.Combine(root, "export")));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcCollisionCommand.Execute("absent.gbc", new GbcCollisionCommand.Options(1, 0, 0), null, cancelled.Token));
    }

    [Fact]
    public void CommandRequiresLevelAndCoordinatesAndExposesNativeStateOverrides()
    {
        var command = GbcCollisionCommand.Create();
        Assert.Equal("gbc-collision", command.Name);
        Assert.NotEmpty(command.Parse(["source.gbc"]).Errors);
        Assert.Empty(command.Parse(["source.gbc", "--level", "1", "--x", "2064", "--y", "664"]).Errors);
        Assert.Empty(command.Parse([
            "source.gbc", "--level", "1", "--x", "2064", "--y", "664", "--height-reduction", "32",
            "--active-plane", "160", "--flag-cc", "65", "--flag-cd", "82", "--flag-ce", "99", "--flag-d1", "116"
        ]).Errors);
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var source = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(source == null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(source!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-collision-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-collision-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected collision test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }
}