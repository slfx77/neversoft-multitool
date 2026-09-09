using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacNativeCommandTests
{
    [Fact]
    public void Manifest_PreservesNativeOffsetsSignedCoordinatesAliasesAndLimits()
    {
        var image = ZodiacNativeFixture.Image();
        var level = ZodiacNativeData.ReadLevel(image, 0, 0x40, token: TestContext.Current.CancellationToken);
        var source = new ZodiacNativeData.Source(image, 90, 100, [level]);
        using var json = JsonDocument.Parse(ZodiacNativeCommand.BuildManifest("source.prc", [1, 2, 3], source));
        var root = json.RootElement;
        Assert.Contains("not executed", root.GetProperty("limitations").GetString());
        var entry = Assert.Single(root.GetProperty("levels").EnumerateArray());
        var rail = Assert.Single(entry.GetProperty("rails").EnumerateArray());
        Assert.Equal(-10, rail.GetProperty("p0")[0].GetInt32());
        Assert.Equal(2, rail.GetProperty("enableIndex").GetInt32());
        Assert.Equal(256, entry.GetProperty("cellRailOffsets")[0][0].GetInt32());
        Assert.Equal(256, entry.GetProperty("cellRailOffsets")[1][0].GetInt32());
        Assert.Equal(4, entry.GetProperty("blocks").GetArrayLength());
    }

    [Fact]
    public void Execute_UnverifiedPrcDoesNotCreateOutputOrChangeSource()
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-native-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.prc");
            var bytes = ZodiacNativeFixture.Prc(ZodiacNativeFixture.Image());
            File.WriteAllBytes(input, bytes);
            var output = Path.Combine(root, "decoded");
            Assert.Equal(1, ZodiacNativeCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            Assert.Equal(bytes, File.ReadAllBytes(input));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Execute_PreCancelledDoesNotReadOrWrite()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacNativeCommand.Execute("missing", null, token: new CancellationToken(true)));
    }
}