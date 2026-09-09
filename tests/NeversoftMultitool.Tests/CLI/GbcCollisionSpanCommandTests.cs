using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.CLI;

public sealed partial class GbcCollisionCommandTests
{
    private static readonly string[] SpanFields = ["worldX", "worldY", "anchorX", "anchorY", "span", "orientation"];
    private static readonly string[] AngleFields = ["magnitudeX", "magnitudeY", "rawAngle", "orientedAngle"];

    [Fact]
    public void VerticalSpanExportsMatchNineOriginalSourceCalculationsAndTheirAnchors()
    {
        WithSource((root, input, original) =>
        {
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3SpanPosition.json")));
            var rows = golden.RootElement.GetProperty("verticalCases");
            Assert.Equal(9, rows.GetArrayLength());
            foreach (var row in rows.EnumerateArray())
            {
                var options = VerticalOptions(row.GetProperty("searchInput")) with { SpanPosition = true };
                var output = Path.Combine(root, "export", $"span-{options.Level}.json");
                Assert.Equal(0, GbcCollisionCommand.Execute(input, options, output));
                using var result = JsonDocument.Parse(File.ReadAllBytes(output));
                var json = result.RootElement;
                Assert.Equal(row.GetProperty("anchorHex").GetString(),
                    json.GetProperty("anchor").GetProperty("nativeAnchorBytesHex").GetString());
                var inspection = json.GetProperty("spanPosition");
                Assert.Equal("evaluated", inspection.GetProperty("status").GetString());
                Assert.Equal(GbcThps3SpanPosition.CoordinatePolicy,
                    inspection.GetProperty("coordinatePolicy").GetString());
                Assert.Equal(GbcThps3SpanPosition.ResultPolicy, inspection.GetProperty("resultPolicy").GetString());
                var actual = inspection.GetProperty("result");
                var expected = row.GetProperty("result");
                var inputs = row.GetProperty("inputs");
                var fields = SpanFields;
                for (var i = 0; i < fields.Length; i++)
                {
                    Assert.Equal(inputs[i].GetInt32(), I(actual, fields[i]));
                }

                foreach (var field in AngleFields)
                {
                    Assert.Equal(I(expected, field), I(actual, field));
                }

                Assert.Equal(expected.GetProperty("negativeX").GetBoolean(),
                    actual.GetProperty("negativeX").GetBoolean());
                Assert.Equal(I(expected, "position"), I(actual, "positionD7C0"));
                Assert.Equal(expected.GetProperty("tableValue").GetRawText(),
                    actual.GetProperty("tableValue").GetRawText());
                if (expected.GetProperty("lookupAddress").ValueKind == JsonValueKind.Null)
                {
                    Assert.Equal(JsonValueKind.Null, actual.GetProperty("lookupSource").ValueKind);
                }
                else
                {
                    Assert.Equal(I(expected, "lookupAddress"), I(actual.GetProperty("lookupSource"), "address"));
                }

                var sources = inspection.GetProperty("sources");
                Assert.Equal(3, sources.GetArrayLength());
                foreach (var source in sources.EnumerateArray())
                {
                    var reference = golden.RootElement.GetProperty("sources").EnumerateArray()
                        .Single(value =>
                            value.GetProperty("role").GetString() == source.GetProperty("role").GetString());
                    Assert.Equal(I(reference, "romOffset"), I(source, "romOffset"));
                    Assert.Equal(I(reference, "bytes"), I(source, "bytes"));
                    Assert.Equal(reference.GetProperty("sha256").GetString(), source.GetProperty("sha256").GetString());
                    Assert.Equal(
                        Convert.ToHexStringLower(
                            SHA256.HashData(original.AsSpan(I(source, "romOffset"), I(source, "bytes")))),
                        source.GetProperty("sha256").GetString());
                }
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SpanRequiresVerticalReportsNoAnchorAndIsOmittedByDefaultWithoutChangingSources()
    {
        WithSource((root, input, original) =>
        {
            using var golden = VerticalGolden();
            var sample = golden.RootElement.GetProperty("native").EnumerateArray()
                .First(row => I(row.GetProperty("returned"), "A") < 0x10);
            var options = VerticalOptions(sample);
            var output = Path.Combine(root, "export", "span.json");
            Assert.Equal(1, GbcCollisionCommand.Execute(input,
                options with { Vertical = false, MaximumSteps = null, SpanPosition = true }, output));
            Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
            Assert.Equal(0, GbcCollisionCommand.Execute(input, options, output));
            using (var plain = JsonDocument.Parse(File.ReadAllBytes(output)))
            {
                Assert.False(plain.RootElement.TryGetProperty("spanPosition", out _));
            }

            Assert.Equal(0, GbcCollisionCommand.Execute(input, options with { SpanPosition = true }, output));
            using (var inspected = JsonDocument.Parse(File.ReadAllBytes(output)))
            {
                Assert.Equal(JsonValueKind.Null, inspected.RootElement.GetProperty("anchor").ValueKind);
                var span = inspected.RootElement.GetProperty("spanPosition");
                Assert.Equal("noLargerClassAnchor", span.GetProperty("status").GetString());
                Assert.Equal(JsonValueKind.Null, span.GetProperty("result").ValueKind);
                Assert.Equal(3, span.GetProperty("sources").GetArrayLength());
            }

            var retained = File.ReadAllBytes(output);
            Assert.Equal(1, GbcCollisionCommand.Execute(input,
                options with { Vertical = false, MaximumSteps = null, SpanPosition = true }, output));
            Assert.Equal(retained, File.ReadAllBytes(output));
            Assert.Equal(1, GbcCollisionCommand.Execute(input, options with { SpanPosition = true }, input));
            var adjacent = Path.Combine(root, "source-catalog.json");
            File.WriteAllText(adjacent, "preserved source metadata");
            Assert.Equal(1, GbcCollisionCommand.Execute(input, options with { SpanPosition = true }, adjacent));
            Assert.Equal("preserved source metadata", File.ReadAllText(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
        Assert.Empty(GbcCollisionCommand.Create().Parse([
            "source.gbc", "--level", "1", "--x", "2160", "--y", "720",
            "--vertical", "--span-position"
        ]).Errors);
    }
}