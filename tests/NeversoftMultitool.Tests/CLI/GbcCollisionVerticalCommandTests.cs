using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed partial class GbcCollisionCommandTests
{
    private static readonly string[] RegisterFields = ["A", "F", "BC", "DE", "HL"];

    [Fact]
    public void VerticalExportsMatchFiveNaturalReturnsAndAnOriginalLargerClass()
    {
        WithSource((root, input, original) =>
        {
            using var golden = VerticalGolden();
            var samples = golden.RootElement.GetProperty("native").EnumerateArray().ToList();
            samples.Add(golden.RootElement.GetProperty("source").EnumerateArray().First(row =>
                row.GetProperty("bounded").GetBoolean() && I(row.GetProperty("returned"), "A") >= 16));
            foreach (var sample in samples)
            {
                var output = Path.Combine(root, "export", sample.GetProperty("name").GetString() + ".json");
                Assert.Equal(0, GbcCollisionCommand.Execute(input, VerticalOptions(sample), output));
                using var doc = JsonDocument.Parse(File.ReadAllBytes(output));
                var json = doc.RootElement;
                Assert.Equal("verticalSearch", json.GetProperty("mode").GetString());
                Assert.Equal(golden.RootElement.GetProperty("romSha256").GetString(),
                    json.GetProperty("sourceSha256").GetString());
                Assert.Empty(json.GetProperty("defaultedOptions").EnumerateArray());
                var search = json.GetProperty("search");
                foreach (var field in RegisterFields)
                {
                    Assert.Equal(I(sample.GetProperty("returned"), field), I(search, field.ToLowerInvariant()));
                }

                foreach (var field in StickyFlagFields)
                {
                    Assert.Equal(I(sample.GetProperty("returnedFlags"), field),
                        I(search.GetProperty("flags"), "d" + field[1..]));
                }

                var steps = search.GetProperty("steps").EnumerateArray().ToArray();
                Assert.Equal(
                    sample.GetProperty("queries").GetArrayLength() + sample.GetProperty("columns").GetArrayLength(),
                    steps.Length);
                var queries = steps.Where(step => step.GetProperty("query").ValueKind != JsonValueKind.Null).ToArray();
                for (var i = 0; i < queries.Length; i++)
                {
                    var query = queries[i].GetProperty("query");
                    Assert.Equal(I(sample.GetProperty("queries")[i], "rawWord"), I(query, "hl"));
                    var source = query.GetProperty("dictionaryWordSource");
                    var offset = I(source, "romOffset");
                    Assert.Equal(original[offset] | (original[offset + 1] << 8), I(query, "hl"));
                }

                Assert.Equal(I(sample.GetProperty("returned"), "A") >= 16,
                    json.GetProperty("anchor").ValueKind != JsonValueKind.Null);
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void VerticalBudgetAndSourceProtectionsPublishNothingOnFailure()
    {
        WithSource((root, input, original) =>
        {
            using var golden = VerticalGolden();
            var missing = golden.RootElement.GetProperty("source").EnumerateArray()
                .First(row => !row.GetProperty("bounded").GetBoolean());
            var bounded = VerticalOptions(golden.RootElement.GetProperty("native")[0]);
            var output = Path.Combine(root, "export", "vertical.json");
            Assert.Equal(1, GbcCollisionCommand.Execute(input, VerticalOptions(missing), output));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, bounded with { MaximumSteps = 0 }, output));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, bounded with { MaximumSteps = 4097 }, output));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, bounded with { FlagCc = 0 }, output));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, bounded with { Vertical = false }, output));
            Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, bounded, input));
            Assert.Throws<OperationCanceledException>(() =>
                GbcCollisionCommand.Execute(input, bounded, output, new CancellationToken(true)));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "retained output");
            Assert.Equal(1, GbcCollisionCommand.Execute(input, VerticalOptions(missing), output));
            Assert.Equal("retained output", File.ReadAllText(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void VerticalDefaultsAndCommandOptionsAreExplicit()
    {
        WithSource((root, input, _) =>
        {
            using var golden = VerticalGolden();
            var sample = golden.RootElement.GetProperty("source").EnumerateArray().First(row =>
                row.GetProperty("bounded").GetBoolean() && I(row, "plane") == 0 && I(row, "heightReduction") == 0);
            var options = VerticalOptions(sample) with
            {
                HeightReduction = null,
                ActivePlane = null,
                MaximumSteps = null
            };
            var output = Path.Combine(root, "export", "defaults.json");
            Assert.Equal(0, GbcCollisionCommand.Execute(input, options, output));
            using var result = JsonDocument.Parse(File.ReadAllBytes(output));
            Assert.Equal(["height-reduction", "active-plane", "max-steps"],
                result.RootElement.GetProperty("defaultedOptions").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal(512, I(result.RootElement.GetProperty("search"), "maximumSteps"));
        });
        Assert.Empty(GbcCollisionCommand.Create().Parse([
            "source.gbc", "--level", "1", "--x", "1912", "--y", "728",
            "--vertical", "--max-steps", "512", "--height-reduction", "32"
        ]).Errors);
    }

    private JsonDocument VerticalGolden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3VerticalCollision.json")));
    }

    private static GbcCollisionCommand.Options VerticalOptions(JsonElement row)
    {
        return new GbcCollisionCommand.Options(I(row, "level"), I(row, "x"), I(row, "y"),
            I(row, "heightReduction"), I(row, "plane"), Vertical: true,
            MaximumSteps: I(row, "limit"));
    }
}