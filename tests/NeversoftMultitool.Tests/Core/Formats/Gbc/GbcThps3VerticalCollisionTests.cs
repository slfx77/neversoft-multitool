using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3VerticalCollisionTests(TestPaths paths)
{
    [Fact]
    public void AllOriginalSourceCasesMatchRegistersStickyFlagsAndOrderedHelpers()
    {
        var collision = Collision();
        using var golden = Golden();
        var successes = 0;
        var rejected = 0;
        foreach (var row in golden.RootElement.GetProperty("source").EnumerateArray())
        {
            if (!row.GetProperty("bounded").GetBoolean())
            {
                Assert.Throws<InvalidDataException>(() => Run(collision, row, token: TestContext.Current.CancellationToken));
                rejected++;
            }
            else
            {
                Equal(row, Run(collision, row, token: TestContext.Current.CancellationToken));
                successes++;
            }
        }

        Assert.Equal(3751, successes);
        Assert.Equal(26, rejected);
        Assert.Equal(2302138, golden.RootElement.GetProperty("totals").GetProperty("instructions").GetInt32());
    }

    [Fact]
    public void FiveRetainedNaturalReturnsMatchOriginalRegistersAndFlags()
    {
        var collision = Collision();
        using var golden = Golden();
        var rows = golden.RootElement.GetProperty("native");
        Assert.Equal(5, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            Equal(row, Run(collision, row, token: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void BudgetCancellationAndInvalidInputsDoNotChangeSubsequentSearches()
    {
        var collision = Collision();
        using var golden = Golden();
        var row = golden.RootElement.GetProperty("source").EnumerateArray().First(value =>
            value.GetProperty("bounded").GetBoolean() && value.GetProperty("columns").GetArrayLength() > 0);
        var original = Run(collision, row, token: TestContext.Current.CancellationToken);
        Assert.True(original.Steps.Count > 1);
        Equal(row, Run(collision, row, original.Steps.Count, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => Run(collision, row, original.Steps.Count - 1, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => Run(collision, row, token: new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(collision, row, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(collision, row, 4097, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.SearchVertical(9, 64, 64, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.SearchVertical(0, 64, 64, 0, 65535, token: TestContext.Current.CancellationToken));
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps3Collision.VerticalStep>)original.Steps).Clear());
        Equal(row, Run(collision, row, token: TestContext.Current.CancellationToken));
    }

    private static GbcThps3Collision.VerticalResult Run(GbcThps3Collision collision, JsonElement row,
        int? limit = null, CancellationToken token = default)
    {
        return collision.SearchVertical(I(row, "level"),
            (ushort)I(row, "x"), (ushort)I(row, "y"), (byte)I(row, "plane"),
            (ushort)I(row, "heightReduction"), limit ?? I(row, "limit"), token);
    }

    private static void Equal(JsonElement row, GbcThps3Collision.VerticalResult result)
    {
        var returned = row.GetProperty("returned");
        Assert.Equal(I(returned, "A"), result.A);
        Assert.Equal(I(returned, "F"), result.F);
        Assert.Equal(I(returned, "BC"), result.BC);
        Assert.Equal(I(returned, "DE"), result.DE);
        Assert.Equal(I(returned, "HL"), result.HL);
        Assert.Equal(I(row, "planeLatch"), result.ActivePlaneD7D0);
        Assert.Equal(Flags(row.GetProperty("returnedFlags")), result.Flags);
        var queries = result.Steps.Where(step => step.Query is not null).ToArray();
        var columns = result.Steps.Where(step => step.Column is not null).ToArray();
        Assert.Equal(row.GetProperty("queries").GetArrayLength(), queries.Length);
        Assert.Equal(row.GetProperty("columns").GetArrayLength(), columns.Length);
        Assert.Equal(Enumerable.Range(0, result.Steps.Count), result.Steps.Select(step => step.Index));
        foreach (var step in result.Steps)
        {
            Assert.True(step.Query is null != step.Column is null);
        }

        for (var i = 0; i < queries.Length; i++)
        {
            var expected = row.GetProperty("queries")[i];
            var query = queries[i].Query!;
            Assert.Equal(I(expected, "x"), query.BC);
            Assert.Equal(I(expected, "y"), query.DE);
            Assert.Equal(I(expected, "rawWord"), query.HL);
            Assert.Equal(I(expected, "resultClass"), queries[i].Classification!.Value.A);
            Assert.Equal(Flags(expected.GetProperty("flags")), queries[i].Classification!.Value.Flags);
            Assert.Equal(Flags(expected.GetProperty("beforeFlags")), queries[i].BeforeFlags);
        }

        for (var i = 0; i < columns.Length; i++)
        {
            var expected = row.GetProperty("columns")[i];
            var output = expected.GetProperty("returned");
            var column = columns[i].Column!;
            Assert.Equal(I(expected, "shape"), column.Shape);
            Assert.Equal(I(expected, "x"), column.InputX);
            Assert.Equal(I(expected, "y"), column.InputY);
            Assert.Equal(expected.GetProperty("hit").GetBoolean(), column.Hit);
            Assert.Equal(I(output, "A"), column.A);
            Assert.Equal(I(output, "F"), column.F);
            Assert.Equal(I(output, "BC"), column.B * 256 + column.C);
            Assert.Equal(I(output, "DE"), column.DE);
            Assert.Equal(I(output, "HL"), column.HL);
        }
    }

    private GbcThps3Collision Collision()
    {
        var file = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(file is null, "THPS3 GBC cartridge is unavailable");
        return new GbcThps3Collision(GbcThps3LevelCatalog.Load(File.ReadAllBytes(file)));
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3VerticalCollision.json")));
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static GbcThps3Collision.SearchFlags Flags(JsonElement value)
    {
        return new GbcThps3Collision.SearchFlags((byte)I(value, "D7CC"),
            (byte)I(value, "D7CD"), (byte)I(value, "D7CE"), (byte)I(value, "D7D1"));
    }
}