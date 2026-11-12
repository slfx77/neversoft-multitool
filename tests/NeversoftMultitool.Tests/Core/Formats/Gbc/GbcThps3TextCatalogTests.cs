using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3TextCatalogTests(TestPaths paths)
{
    [Fact]
    public void Both64GlyphSheetsAndAllFourStylesMatch512IndependentSourceRasters()
    {
        var catalog = GbcThps3TextCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var count = 0;
        foreach (var row in golden.RootElement.GetProperty("glyphs").EnumerateArray())
        {
            var sheet = row.GetProperty("sheet").GetInt32();
            var code = row.GetProperty("codepoint").GetInt32();
            var glyph = catalog.FontSheets[sheet].Glyphs[code - 32];
            Assert.Equal(row.GetProperty("width").GetByte(), glyph.StoredWidth);
            Assert.Equal(Convert.FromHexString(row.GetProperty("rawHex").GetString()!),
                catalog.ReadGlyphSource(sheet, code));
            foreach (var raster in row.GetProperty("rasters").EnumerateArray())
            {
                using var image = GbcRasterOracle.Image(catalog.RenderGlyph(sheet, code, raster.GetProperty("style").GetInt32(), TestContext.Current.CancellationToken));
                Assert.Equal(8, image.Width);
                Assert.Equal(8, image.Height);
                Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), PixelHash(image));
                count++;
            }
        }

        Assert.Equal(512, count);
        foreach (var style in golden.RootElement.GetProperty("styles").EnumerateArray())
        {
            Assert.Equal(Convert.FromHexString(style.GetProperty("nativePaletteHex").GetString()!),
                catalog.ReadNativePalette(style.GetProperty("index").GetInt32()));
        }

        var source = golden.RootElement.GetProperty("source");
        Assert.Equal(source.GetProperty("template").GetProperty("hex").GetString(),
            Convert.ToHexStringLower(catalog.ReadSource(catalog.Template)));
        Assert.Equal(source.GetProperty("widthTable").GetProperty("hex").GetString(),
            Convert.ToHexStringLower(catalog.ReadSource(catalog.WidthTable)));
        for (var sheet = 0; sheet < 2; sheet++)
        {
            Assert.Equal(source.GetProperty("fontSheets")[sheet].GetProperty("hex").GetString(),
                Convert.ToHexStringLower(catalog.ReadFontSource(sheet)));
        }
    }

    [Fact]
    public void All265OriginalCompositionsMatchNativeBytesAnd4240StyledOrientedRasters()
    {
        var catalog = GbcThps3TextCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var count = 0;
        foreach (var row in golden.RootElement.GetProperty("cases").EnumerateArray())
        {
            foreach (var style in Enumerable.Range(0, 4))
            {
                var composition = catalog.ComposeText(row.GetProperty("first").GetString()!, row.GetProperty("second").GetString()!, style, TestContext.Current.CancellationToken);
                Assert.Equal(row.GetProperty("effectiveLines").EnumerateArray().Select(value => value.GetString()),
                    composition.EffectiveLines);
                Assert.Equal(row.GetProperty("lineWidths").EnumerateArray().Select(value => value.GetInt32()),
                    composition.LineWidths);
                Assert.Equal(row.GetProperty("width").GetInt32(), composition.MeasuredWidth);
                Assert.Equal(row.GetProperty("pieceCount").GetInt32(), composition.PieceCount);
                Assert.Equal(row.GetProperty("fullTemplateHex").GetString(),
                    Convert.ToHexStringLower(composition.ReadFullTemplate()));
                Assert.Equal(row.GetProperty("artHex").GetString(), Convert.ToHexStringLower(composition.ReadArt()));
                Assert.Equal(8 + composition.PieceCount * 3, composition.ReadActiveTemplate().Length);
                foreach (var raster in row.GetProperty("rasters").EnumerateArray()
                             .Where(value => value.GetProperty("style").GetInt32() == style))
                {
                    var flip = raster.GetProperty("flip").GetByte();
                    var layout = composition.GetLayout(flip);
                    Assert.Equal(raster.GetProperty("width").GetInt32(), layout.PixelWidth);
                    Assert.Equal(raster.GetProperty("height").GetInt32(), layout.PixelHeight);
                    Assert.Equal(raster.GetProperty("pixelOriginOffsetX").GetInt32(), layout.PixelOriginOffsetX);
                    Assert.Equal(raster.GetProperty("pixelOriginOffsetY").GetInt32(), layout.PixelOriginOffsetY);
                    Assert.Equal(raster.GetProperty("objectAnchorX").GetInt32(), layout.ObjectAnchorX);
                    Assert.Equal(raster.GetProperty("objectAnchorY").GetInt32(), layout.ObjectAnchorY);
                    using var image = GbcRasterOracle.Image(catalog.RenderComposition(composition, flip, TestContext.Current.CancellationToken));
                    Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), PixelHash(image));
                    count++;
                }
            }
        }

        Assert.Equal(4240, count);
    }

    [Fact]
    public void AtlasCellsRetainEachSourceGlyphAndTransparentBackground()
    {
        var catalog = GbcThps3TextCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        for (var sheet = 0; sheet < 2; sheet++)
        {
            for (var style = 0; style < 4; style++)
            {
                using var atlas = GbcRasterOracle.Image(catalog.RenderAtlas(sheet, style, TestContext.Current.CancellationToken));
                Assert.Equal((64, 64), (atlas.Width, atlas.Height));
                for (var index = 0; index < 64; index++)
                {
                    var bytes = new byte[256];
                    for (var y = 0; y < 8; y++)
                    {
                        for (var x = 0; x < 8; x++)
                        {
                            var pixel = atlas[index % 8 * 8 + x, index / 8 * 8 + y];
                            var at = (y * 8 + x) * 4;
                            bytes[at] = pixel.R;
                            bytes[at + 1] = pixel.G;
                            bytes[at + 2] = pixel.B;
                            bytes[at + 3] = pixel.A;
                        }
                    }

                    Assert.Equal(golden.RootElement.GetProperty("glyphs")[sheet * 64 + index].GetProperty("rasters")[style]
                    .GetProperty("rgbaSha256").GetString(), Hash(bytes));
                }
            }
        }
    }

    [Fact]
    public void ShorteningEventsReconstructEffectiveLinesWithoutChangingOriginalInput()
    {
        var catalog = GbcThps3TextCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        var first = string.Concat(Enumerable.Repeat("AEIOU", 6));
        var second = new string('Z', 31);
        var composition = catalog.ComposeText(first, second, 2, TestContext.Current.CancellationToken);
        Assert.Equal([first, second], composition.OriginalLines);
        var lines = new[] { first.ToList(), second.ToList() };
        foreach (var action in composition.ShorteningEvents)
        {
            Assert.Equal(action.Original, (byte)lines[action.Line][action.Index]);
            if (action.Kind == "replaceVowel")
            {
                Assert.Equal((byte)39, action.Replacement);
                Assert.Contains((char)action.Original, "AEIOU");
                lines[action.Line][action.Index] = '\'';
            }
            else
            {
                Assert.Equal("truncate", action.Kind);
                Assert.Null(action.Replacement);
                Assert.Equal(lines[action.Line].Count - 1, action.Index);
                lines[action.Line].RemoveAt(action.Index);
            }
        }

        Assert.Equal(lines.Select(line => new string(line.ToArray())), composition.EffectiveLines);
        Assert.All(composition.LineWidths, width => Assert.InRange(width, 0, 64));
        Assert.Equal(["", "!"], catalog.ComposeText("", "!", token: TestContext.Current.CancellationToken).EffectiveLines);
    }

    [Fact]
    public void SourceAndCompositionSnapshotsAreImmutableAndOnlyRegisteredSourcesCanBeRead()
    {
        var rom = Rom();
        var catalog = GbcThps3TextCatalog.Load(rom, TestContext.Current.CancellationToken);
        var composition = catalog.ComposeText("GET READY", "3", 2, TestContext.Current.CancellationToken);
        var before = composition.ReadArt();
        rom[0x3A55] ^= 1;
        composition.ReadArt()[0] ^= 1;
        composition.ReadFullTemplate()[0] ^= 1;
        catalog.ReadGlyphSource(0, 33)[0] ^= 1;
        Assert.Equal(before, composition.ReadArt());
        Assert.Equal(before, catalog.ComposeText("GET READY", "3", 2, TestContext.Current.CancellationToken).ReadArt());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)composition.EffectiveLines)[0] = "CHANGED");
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.Template with { Bytes = 31 }));
        foreach (var source in catalog.Sources)
        {
            Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
        }
    }

    [Fact]
    public void UnownedCharactersEmptySpriteBadSelectorsAndCancellationReject()
    {
        var rom = Rom();
        var catalog = GbcThps3TextCatalog.Load(rom, TestContext.Current.CancellationToken);
        foreach (var text in new[] { "\0", "lowercase", "`", "é", new string('A', 32) })
        {
            Assert.Throws<ArgumentException>(() => catalog.ComposeText(text, " ", token: TestContext.Current.CancellationToken));
        }

        Assert.Throws<ArgumentException>(() => catalog.ComposeText("", "", token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ComposeText("A", "", 4, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadGlyphSource(2, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadGlyphSource(0, 96));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderText("A", "", flip: 1, token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            catalog.ComposeText("A", "", token: new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderAtlas(0, token: new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => GbcThps3TextCatalog.Load(rom, new CancellationToken(true)));
        rom[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps3TextCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3TextCatalog.Load(new byte[16], TestContext.Current.CancellationToken));
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Text.json")));
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string PixelHash(Image<Rgba32> image)
    {
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return Hash(pixels);
    }
}