using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcSpritePlaneTests(TestPaths paths)
{
    [Fact]
    public void FourRetainedHardwareSnapshotsMatch1573OpaquePixelsIncluding236FromBankOne()
    {
        using var golden = Golden();
        var pixels = 0;
        var bankOne = 0;
        foreach (var row in golden.RootElement.GetProperty("native").EnumerateArray())
        {
            using var image = GbcRasterOracle.Image(GbcSpritePlane.Render(Bytes(row, "hardwareOamHex"), Bytes(row, "vramHex"),
                Bytes(row, "objectPaletteHex"), TestContext.Current.CancellationToken));
            var rgba = new byte[160 * 144 * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(row.GetProperty("spritePlaneRgbaSha256").GetString(), Hash(rgba));
            var opaque = new List<byte>();
            foreach (var index in row.GetProperty("nativeOpaquePixelIndices").EnumerateArray())
            {
                opaque.AddRange(rgba.AsSpan(index.GetInt32() * 4, 4).ToArray());
                pixels++;
            }

            Assert.Equal(row.GetProperty("nativeOpaqueRgbaSha256").GetString(), Hash(opaque.ToArray()));
            bankOne += row.GetProperty("comparedPixelsByVramBank")[1].GetInt32();
        }

        Assert.Equal(1573, pixels);
        Assert.Equal(236, bankOne);
    }

    [Fact]
    public void All135SourceDerivedSyntheticCasesMatchBanksPriorityFlipsAndScanlineQuota()
    {
        using var golden = Golden();
        var synthetic = golden.RootElement.GetProperty("synthetic");
        var vram = Bytes(synthetic, "vramHex");
        var palette = Bytes(synthetic, "objectPaletteHex");
        var count = 0;
        foreach (var row in synthetic.GetProperty("cases").EnumerateArray())
        {
            using var image = GbcRasterOracle.Image(GbcSpritePlane.Render(Bytes(row, "hardwareOamHex"), vram, palette,
                TestContext.Current.CancellationToken));
            var rgba = new byte[160 * 144 * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(row.GetProperty("rgbaSha256").GetString(), Hash(rgba));
            Assert.Equal(row.GetProperty("opaquePixels").GetInt32(),
                Enumerable.Range(0, 160 * 144).Count(index => rgba[index * 4 + 3] != 0));
            count++;
        }

        Assert.Equal(135, count);
    }

    [Fact]
    public void InvalidHardwareExtentsAndCancelledRendersDoNotMutateInputs()
    {
        var oam = new byte[160];
        var vram = new byte[16384];
        var palette = new byte[64];
        Assert.Throws<ArgumentException>(() => GbcSpritePlane.Render(new byte[159], vram, palette));
        Assert.Throws<ArgumentException>(() => GbcSpritePlane.Render(oam, new byte[8192], palette));
        Assert.Throws<ArgumentException>(() => GbcSpritePlane.Render(oam, vram, new byte[63]));
        Assert.Throws<OperationCanceledException>(() => GbcSpritePlane.Render(oam, vram, palette, new(true)));
        Assert.All(oam.Concat(vram).Concat(palette), value => Assert.Equal(0, value));
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcSpritePlane.json")));
    private static byte[] Bytes(JsonElement row, string property) => Convert.FromHexString(row.GetProperty(property).GetString()!);
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
