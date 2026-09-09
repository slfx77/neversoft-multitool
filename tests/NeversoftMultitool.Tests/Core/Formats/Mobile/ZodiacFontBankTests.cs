using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacFontBankTests(TestPaths paths)
{
    [CorpusFact]
    public void AllNativeSourceStreamsMappingsAndPalettesMatchIndependentReference()
    {
        var bank = Load();
        using var json = Golden();
        var root = json.RootElement;
        Assert.Equal(root.GetProperty("armSha256").GetString(), bank.ArmSha256);
        var fonts = root.GetProperty("fonts").EnumerateArray().ToArray();
        Assert.Equal(5, bank.Fonts.Count);
        for (var i = 0; i < fonts.Length; i++)
        {
            var expected = fonts[i];
            var font = bank.Fonts[i];
            var streams = expected.GetProperty("streams").EnumerateArray().ToArray();
            Assert.Equal(expected.GetProperty("member").GetProperty("sha256").GetString(), font.Source.Sha256);
            Assert.Equal(Int(expected, "secondStreamOffset"), font.SecondStreamOffset);
            Assert.Equal(Convert.FromHexString(expected.GetProperty("headerHex").GetString()!), font.Header.Data);
            Assert.Equal(Convert.FromHexString(expected.GetProperty("opaqueHeaderTailHex").GetString()!),
                font.OpaqueHeaderTail.Data);
            Assert.Equal(Int(expected, "glyphCount"), font.GlyphCount);
            Assert.Equal(Int(expected, "nativeSpaceAdvance"), font.NativeSpaceAdvance);
            var actualStreams = new[] { font.MetadataStream, font.PixelStream };
            for (var s = 0; s < 2; s++)
            {
                Assert.Equal(Int(streams[s], "offset"), actualStreams[s].Stored.Offset);
                Assert.Equal(Int(streams[s], "storedLength"), actualStreams[s].Stored.Size);
                Assert.Equal(streams[s].GetProperty("sha256").GetString(), actualStreams[s].Stored.Sha256);
                Assert.Equal(streams[s].GetProperty("decodedSha256").GetString(), actualStreams[s].Decoded.Sha256);
                Assert.Equal(Int(streams[s], "decodedLength"), actualStreams[s].Decoded.Size);
            }

            Assert.Equal(Ints(expected, "characterMap"), font.Codes.Select(code => code.GlyphIndex));
            Assert.Equal(Ints(expected, "rawAdvances"), font.Codes.Select(code => (int)code.RawAdvance));
            Assert.Equal(Ints(expected, "nativeAdvances"), font.Codes.Select(code => (int)code.NativeAdvance));
            foreach (var row in expected.GetProperty("glyphs").EnumerateArray())
            {
                var glyph = font.Glyphs[Int(row, "index")];
                Assert.Equal(row.GetProperty("encodedSha256").GetString(), glyph.Source.Sha256);
                Assert.Equal(Int(row, "decodedOffset"), glyph.Source.Offset);
                Assert.Equal(Int(row, "encodedLength"), glyph.Source.Size);
                Assert.Equal(Ints(row, "codes"), glyph.Codes);
            }
        }

        foreach (var row in root.GetProperty("textPalettes").EnumerateArray())
        {
            var palette = bank.Palettes[Int(row, "index")];
            Assert.Equal(Int(row, "offset"), palette.Source.Offset);
            Assert.Equal(Ints(row, "rawRgb555"), palette.Colors.Select(color => (int)color.Rgb555));
            Assert.Equal(Ints(row, "rgb565"), palette.Colors.Select(color => (int)color.Rgb565));
        }

        foreach (var row in root.GetProperty("fontSelectors").EnumerateArray())
        {
            var selector = bank.FontSelectors[Int(row, "index")];
            Assert.Equal(row.GetProperty("path").GetString(), selector.Path);
            Assert.Equal(row.GetProperty("name").GetString(), selector.Name);
            Assert.Equal(Int(row, "pathOffset"), selector.PathSource.Offset);
            Assert.Equal(Int(row, "iconMappingFamily"), selector.IconMappingFamily);
            Assert.Equal(selector.Name, bank.Fonts[selector.FontIndex].Name);
        }

        foreach (var row in root.GetProperty("iconMappings").EnumerateArray())
        {
            var mapping = bank.IconMappings.Single(mapping => mapping.Family == Int(row, "family"));
            Assert.Equal(Int(row, "offset"), mapping.Source.Offset);
            Assert.Equal(
                row.GetProperty("entries").EnumerateArray().Select(entry =>
                    new ZodiacFontBank.IconCode(entry.GetProperty("code").GetUInt32(), Int(entry, "icon"))),
                mapping.Codes);
        }

        foreach (var row in root.GetProperty("proofs").EnumerateArray())
        {
            var proof = bank.ArmSources.Single(proof => proof.Name == row.GetProperty("name").GetString());
            Assert.Equal(Int(row, "offset"), proof.Source.Offset);
            Assert.Equal(Int(row, "length"), proof.Source.Size);
            Assert.Equal(row.GetProperty("sha256").GetString(), proof.Source.Sha256);
        }
    }

    [CorpusFact]
    public void EveryGlyphPaletteAndIconMatchesIndependentPixelsAndAtlasCrops()
    {
        var bank = Load();
        using var json = Golden();
        var root = json.RootElement;
        var fonts = root.GetProperty("fonts").EnumerateArray().ToArray();
        var count = 0;
        for (var f = 0; f < fonts.Length; f++)
        {
            for (var p = 0; p < 5; p++)
            {
                var atlas = bank.RenderFontAtlas(f, p, TestContext.Current.CancellationToken);
                foreach (var row in fonts[f].GetProperty("glyphs").EnumerateArray())
                {
                    var index = Int(row, "index");
                    var cell = bank.RenderGlyph(f, index, p);
                    Assert.Equal(row.GetProperty("paletteRgbaSha256")[p].GetString(), Hash(cell.Rgba));
                    Assert.Equal(cell.Rgba, Crop(atlas, atlas.Rectangles[index]));
                    count++;
                }

                // Every unassigned atlas cell must stay transparent.
                for (var i = bank.Fonts[f].GlyphCount; i < atlas.Width / 16 * (atlas.Height / 16); i++)
                {
                    Assert.All(Crop(atlas, new ZodiacFontBank.Rectangle(i, i % 16 * 16, i / 16 * 16, 16, 16)),
                    value => Assert.Equal(0, value));
                }
            }
        }

        Assert.Equal(1785, count);
        var icons = bank.RenderIconAtlas();
        foreach (var row in root.GetProperty("icons").EnumerateArray())
        {
            var index = Int(row, "index");
            var rendered = bank.RenderIcon(index);
            Assert.Equal(row.GetProperty("sha256").GetString(), bank.Icons[index].Source.Sha256);
            Assert.Equal(row.GetProperty("rgbaSha256").GetString(), Hash(rendered.Rgba));
            Assert.Equal(rendered.Rgba, Crop(icons, icons.Rectangles[index]));
        }

        Assert.Equal(18, icons.Rectangles.Count);
    }

    [Fact]
    public void NativeRepeatLiteralZeroRunAndClippedFinalConsumptionHaveExactBounds()
    {
        Assert.Equal(new byte[] { 7, 7, 7 }, ZodiacFontBank.DecodeRle40([0x40, 3, 0, 0, 255, 7], 3, token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 3, 5 }, ZodiacFontBank.DecodeRle40([0x40, 2, 0, 0, 127, 3, 5], 2, token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 17 }, ZodiacFontBank.DecodeRle40([0x40, 1, 0, 0, 128, 99, 0, 17], 1, token: TestContext.Current.CancellationToken));
        foreach (var bytes in new byte[][]
                 {
                     [], [0x40, 0, 0, 0], [0x41, 1, 0, 0, 129, 7], [0x40, 1, 0, 0],
                     [0x40, 1, 0, 0, 129], [0x40, 2, 0, 0, 1, 7], [0x40, 1, 0, 0, 129, 7, 9]
                 })
        {
            Assert.Throws<InvalidDataException>(() => ZodiacFontBank.DecodeRle40(bytes, 10, TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => ZodiacFontBank.DecodeRle40([0x40, 3, 0, 0, 255, 7], 2, TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => ZodiacFontBank.DecodeRle40([], 10, cancelled.Token));
    }

    [Fact]
    public void MetadataReferencesOpaqueBytesAndNativeSpaceAdvanceArePreservedWithoutRepair()
    {
        var metadata = new byte[520];
        metadata[0] = 128;
        metadata[1] = 1;
        metadata[2] = metadata[3] = 16;
        byte[] opaque = [0xFE, 0xCA, 0xEF, 0xBE];
        opaque.CopyTo(metadata, 4);
        metadata.AsSpan(264).Fill(17);
        metadata[264 + 32] = 15;
        var pixels = new byte[128];
        pixels[0] = 0x21;
        var bytes = FontFixture(metadata, pixels);
        var font = ZodiacFontBank.ParseFont("synthetic", bytes, TestContext.Current.CancellationToken);
        Assert.Equal(opaque, font.OpaqueHeaderTail.Data);
        Assert.Equal(3, font.NativeSpaceAdvance);
        Assert.Equal(7, font.Codes[32].NativeAdvance);
        Assert.Equal(8, font.Codes[33].NativeAdvance);
        Assert.Equal(metadata, font.MetadataStream.Decoded.Data);
        Assert.Equal(pixels, font.PixelStream.Decoded.Data);
        Array.Clear(bytes);
        Assert.Equal(metadata, font.MetadataStream.Decoded.Data);
        metadata[8] = 1;
        Assert.Throws<InvalidDataException>(() =>
            ZodiacFontBank.ParseFont("bad-reference", FontFixture(metadata, pixels), TestContext.Current.CancellationToken));
        metadata[8] = 0;
        metadata[2] = 8;
        Assert.Throws<InvalidDataException>(() =>
            ZodiacFontBank.ParseFont("bad-dimensions", FontFixture(metadata, pixels), TestContext.Current.CancellationToken));
        metadata[2] = 16;
        Assert.Throws<InvalidDataException>(() =>
            ZodiacFontBank.ParseFont("bad-extent", FontFixture(metadata, new byte[127]), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void IndexedLowNibbleTransparencyAndNativeGreenBitDifferFromDirectIcons()
    {
        var pixels = new byte[128];
        pixels[0] = 0x21;
        pixels[1] = 3;
        var palette = new ushort[16];
        palette[0] = 0xFFFF;
        palette[1] = 31;
        palette[2] = 992;
        palette[3] = 31744;
        var rgba = ZodiacFontBank.RenderIndexed(pixels, palette, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 251, 0, 255, 0, 0, 255, 255, 0, 0, 0, 0 }, rgba[..16]);
        var direct = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(direct, 0xF81F);
        BinaryPrimitives.WriteUInt16LittleEndian(direct.AsSpan(4), 0x07E0);
        rgba = ZodiacFontBank.RenderDirect(direct, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 255, 0, 255, 0, 255 }, rgba[..12]);
    }

    [CorpusFact]
    public void OwnedSourcesCollectionsAndRasterResultsCannotMutateFutureExports()
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var members = Members();
        var bank = ZodiacFontBank.Load(prc, members);
        var expected = bank.RenderFontAtlas(0, 0).Rgba;
        var icon = bank.RenderIcon(0).Rgba;
        Array.Clear(prc);
        foreach (var bytes in members.Values)
        {
            Array.Clear(bytes);
        }

        Array.Clear(bank.Fonts[0].Source.Data);
        Array.Clear(bank.Fonts[0].MetadataStream.Decoded.Data);
        Array.Clear(bank.Palettes[0].Source.Data);
        Array.Clear(bank.RenderIcon(0).Rgba);
        Assert.Equal(expected, bank.RenderFontAtlas(0, 0).Rgba);
        Assert.Equal(icon, bank.RenderIcon(0).Rgba);
        Assert.Throws<NotSupportedException>(() => ((IList<ZodiacFontBank.Font>)bank.Fonts).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ZodiacFontBank.CharacterCode>)bank.Fonts[0].Codes).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.RenderFontAtlas(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.RenderFontAtlas(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.RenderGlyph(0, bank.Fonts[0].GlyphCount, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.RenderIcon(18));
        Assert.Throws<NotSupportedException>(() => ZodiacFontBank.Load(ZodiacCorpus.ReadPrc(paths), members));
    }

    private ZodiacFontBank Load()
    {
        return ZodiacFontBank.Load(ZodiacCorpus.ReadPrc(paths), Members(), TestContext.Current.CancellationToken);
    }

    private Dictionary<string, byte[]> Members()
    {
        var bytes = ZodiacProjectionTests.ReadArchive(paths);
        return ZodiacArchive.GetFileList(bytes)
            .Where(entry => entry.Name.EndsWith(".fnt", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(entry => entry.Name, entry => bytes.AsSpan((int)entry.Offset, (int)entry.Size).ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacFonts.json")));
    }

    private static int Int(JsonElement row, string key)
    {
        return row.GetProperty(key).GetInt32();
    }

    private static int[] Ints(JsonElement row, string key)
    {
        return row.GetProperty(key).EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static byte[] Crop(ZodiacFontBank.Raster atlas, ZodiacFontBank.Rectangle rectangle)
    {
        var bytes = new byte[1024];
        for (var row = 0; row < 16; row++)
        {
            atlas.Rgba.AsSpan(((rectangle.Y + row) * atlas.Width + rectangle.X) * 4, 64).CopyTo(bytes.AsSpan(row * 64));
        }

        return bytes;
    }

    private static byte[] FontFixture(byte[] metadata, byte[] pixels)
    {
        var first = Literal(metadata);
        var second = Literal(pixels);
        var result = new byte[4 + first.Length + second.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)(4 + first.Length));
        first.CopyTo(result, 4);
        second.CopyTo(result, 4 + first.Length);
        return result;
    }

    private static byte[] Literal(byte[] bytes)
    {
        using var result = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, ((uint)bytes.Length << 8) | 0x40);
        result.Write(header);
        for (var at = 0; at < bytes.Length; at += 128)
        {
            var count = Math.Min(128, bytes.Length - at);
            result.WriteByte((byte)(count - 1));
            result.Write(bytes.AsSpan(at, count));
        }

        return result.ToArray();
    }
}