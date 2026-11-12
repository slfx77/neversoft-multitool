using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3BitmapCatalogTests(TestPaths paths)
{
    [Fact]
    public void EveryAuthoredBitmapAndSourceStreamMatchesIndependentReference()
    {
        var rom = LoadRom();
        var catalog = GbcThps3BitmapCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.Equal(9, catalog.Bitmaps.Count);
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Bitmaps.json")));
        var count = 0;
        foreach (var bitmap in catalog.Bitmaps)
        {
            var expected = golden.RootElement.GetProperty("bitmaps")[bitmap.Index];
            Assert.Equal(expected.GetProperty("descriptor_offset").GetInt32(), bitmap.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptor_hex").GetString(), bitmap.DescriptorHex);
            Assert.Equal(bitmap.DescriptorHex, Convert.ToHexStringLower(catalog.ReadDescriptor(bitmap.Index)));
            foreach (var source in bitmap.Streams)
            {
                var stream = expected.GetProperty("streams")[source.Slot];
                Assert.Equal(stream.GetProperty("offset").GetInt32(), source.RomOffset);
                Assert.Equal(stream.GetProperty("stored_bytes").GetInt32(), source.StoredBytes);
                Assert.Equal(stream.GetProperty("decoded_bytes").GetInt32(), source.DecodedBytes);
                Assert.Equal(stream.GetProperty("stored_sha256").GetString(), source.StoredSha256);
                Assert.Equal(stream.GetProperty("decoded_sha256").GetString(), source.DecodedSha256);
                Assert.Equal(source.StoredSha256, Hash(catalog.ReadStoredStream(bitmap.Index, source.Slot)));
                Assert.Equal(source.DecodedSha256, Hash(catalog.ReadDecodedStream(bitmap.Index, source.Slot)));
                var stats = stream.GetProperty("counts");

                int Count(string name)
                {
                    return stats.TryGetProperty(name, out var value) ? value.GetInt32() : 0;
                }

                Assert.Equal(Count("literal"), source.LiteralCount);
                Assert.Equal(Count("short"), source.ShortCopyCount);
                Assert.Equal(Count("long") + Count("extended"), source.LongCopyCount);
                Assert.Equal(Count("extended"), source.ExtendedCopyCount);
                count++;
            }

            Assert.Equal(expected.GetProperty("palette").GetProperty("sha256").GetString(),
                Hash(catalog.ReadPalette(bitmap.Index)));
            using var image = GbcRasterOracle.Image(catalog.Render(bitmap.Index, TestContext.Current.CancellationToken));
            Assert.Equal(160, image.Width);
            Assert.Equal(144, image.Height);
            Assert.Equal(expected.GetProperty("rgba_sha256").GetString(), Hash(Pixels(image)));
        }

        Assert.Equal(36, count);
        Assert.Contains("not yet located", catalog.Bitmaps[6].SelectorEvidence);
    }

    [Fact]
    public void SourceAndReturnedBufferMutationsCannotChangeRendering()
    {
        var rom = LoadRom();
        var catalog = GbcThps3BitmapCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.Render(6, TestContext.Current.CancellationToken));
        var hash = Hash(Pixels(before));
        Array.Fill(rom, (byte)0);
        Array.Fill(catalog.ReadPalette(6), (byte)0);
        Array.Fill(catalog.ReadDescriptor(6), (byte)0);
        for (var slot = 0; slot < 4; slot++)
        {
            Array.Fill(catalog.ReadDecodedStream(6, slot), (byte)0);
            Array.Fill(catalog.ReadStoredStream(6, slot), (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.Render(6, TestContext.Current.CancellationToken));
        Assert.Equal(hash, Hash(Pixels(after)));
    }

    [Fact]
    public void IdentityBoundsAndCancellationRejectBeforeReturningAssets()
    {
        Assert.False(GbcThps3BitmapCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps3BitmapCatalog.Load(new byte[1048576], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps3BitmapCatalog.Load(rom, TestContext.Current.CancellationToken);
        rom[^1] ^= 1;
        Assert.False(GbcThps3BitmapCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps3BitmapCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(9, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedStream(0, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(-1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps3BitmapCatalog.Load(rom, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.Render(0, cancellation.Token));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}