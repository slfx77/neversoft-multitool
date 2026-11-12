using System.Security.Cryptography;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps2GenericSpriteCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2GenericSpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void TenFramesRetainExactSourceOwnersSignedAnchorsAndOriginalHelperOam()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(S(root, "romSha256"), catalog.RomSha256);
        Assert.Equal(new[] { 0, 1, 3, 4, 6, 7, 8, 9, 10, 11 }, catalog.Frames.Select(f => f.FrameIndex));
        var sources = root.GetProperty("sources").EnumerateArray().ToArray();
        Assert.Equal(102, sources.Length);
        Assert.Equal(sources.Length, catalog.Sources.Count);
        Assert.Equal(catalog.Sources.Count, catalog.Sources.Select(s => (s.RomOffset, s.Bytes)).Distinct().Count());
        foreach (var expected in sources)
        {
            var source = catalog.Sources.Single(s => s.RomOffset == I(expected, "romOffset") && s.Bytes == I(expected, "bytes"));
            CheckSource(catalog, source, expected);
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
        foreach (var evidence in catalog.SourceEvidence)
        {
            Assert.Contains(sources, s => I(s, "romOffset") == evidence.Source.RomOffset &&
                I(s, "bytes") == evidence.Source.Bytes && s.GetProperty("roles").EnumerateArray()
                    .Any(role => role.GetString() == evidence.Role));
        }
        foreach (var expected in root.GetProperty("frames").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            var frame = catalog.GetFrame(index);
            Assert.Same(frame, catalog.Frames.Single(f => f.FrameIndex == index));
            Assert.Equal(S(expected, "family") == "menuIcons" ? Catalog.Family.MenuIcons : Catalog.Family.GameplayHud, frame.Family);
            Assert.Equal(I(expected, "initializer"), frame.InitializerIndex);
            Assert.Equal(I(expected, "tileAddend"), frame.TileAddend);
            Assert.Equal(I(expected, "paletteAddend"), frame.PaletteAddend);
            CheckSource(catalog, frame.Pointer, expected.GetProperty("pointer"));
            CheckSource(catalog, frame.PieceSource, expected.GetProperty("pieceSource"));
            var initial = catalog.ReadSource(frame.InitializerSource);
            Assert.Equal(initial[3], frame.FrameBase);
            Assert.Equal(index, frame.FrameBase + frame.FrameOffset);
            Assert.Equal(frame.Family == Catalog.Family.MenuIcons ? (int?)null : initial[9], frame.FrameProgram);
            Assert.Equal(expected.GetProperty("pieces").GetArrayLength(), frame.PieceCount);
            var bounds = expected.GetProperty("sourceBounds");
            Assert.Equal(new Catalog.Bounds(I(bounds, "left"), I(bounds, "top"), I(bounds, "width"), I(bounds, "height")), frame.SourceBounds);
            Assert.Equal(I(expected.GetProperty("sourceAnchor"), "x"), frame.SourceBounds.SourceAnchorX);
            Assert.Equal(I(expected.GetProperty("sourceAnchor"), "y"), frame.SourceBounds.SourceAnchorY);
            Assert.Equal(I(expected, "previewWidth"), frame.PreviewWidth);
            Assert.Equal(I(expected, "previewHeight"), frame.PreviewHeight);
            Assert.Equal(expected.GetProperty("isEmpty").GetBoolean(), frame.IsEmpty);
            Assert.Equal(S(expected, "normalizedOamHex"), Hex(catalog.ReadNormalizedOam(index)));
            var call = root.GetProperty("originalCalls").EnumerateArray().Single(c => I(c, "frameIndex") == index);
            Assert.Equal(S(call, "normalizedOamHex"), Hex(catalog.ReadNormalizedOam(index)));
            Assert.Equal(40 - frame.PieceCount, I(call, "returnedCapacity"));
        }
        Assert.Equal(10, I(root.GetProperty("totals"), "originalCalls"));
        Assert.Equal(2934, I(root.GetProperty("totals"), "originalInstructions"));
        Assert.Equal(0, I(root.GetProperty("totals"), "nativeCallBoundaries"));
        Assert.Contains("draw enable clear", Catalog.VisibilityPolicy);
        Assert.Contains("artificial transparent 1x1", Catalog.PreviewPolicy);
    }

    [Fact]
    public void MenuUploadAndAllThirtyNineHudPaletteExpressionsRetainTheirDistinctSources()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(S(root, "menuTileUploadHex"), Hex(catalog.ReadTileUpload(3)));
        Assert.Equal(S(root, "hudTileUploadHex"), Hex(catalog.ReadTileUpload(0)));
        Assert.Equal(S(root, "menuPaletteHex"), Hex(catalog.ReadPalette(3)));
        Assert.Equal(493, catalog.MenuCompressedSource.Bytes);
        Assert.Equal(Hash(catalog.ReadTileUpload(3)), catalog.MenuDecodedSha256);
        Assert.Equal(288, catalog.HudTileSource.Bytes);
        Assert.Equal(39, catalog.PaletteContexts.Count);
        foreach (var expected in root.GetProperty("paletteContexts").EnumerateArray())
        {
            var character = I(expected, "character");
            var clothing = I(expected, "clothing");
            var context = catalog.PaletteContexts[character * 3 + clothing];
            Assert.Equal(character, context.Character);
            Assert.Equal(clothing, context.Clothing);
            CheckSource(catalog, context.Skin, expected.GetProperty("skin"));
            CheckSource(catalog, context.Shared, expected.GetProperty("shared"));
            CheckSource(catalog, context.ClothingWord, expected.GetProperty("clothingWord"));
            Assert.Equal(S(expected, "sha256"), context.Sha256);
            var palette = catalog.ReadPalette(0, character, clothing);
            Assert.Equal(S(expected, "rawHex"), Hex(palette));
            Assert.Equal(context.Sha256, Hash(palette));
            Assert.Equal(catalog.ReadSource(context.ClothingWord), palette[14..16]);
            Assert.Equal(catalog.ReadSource(context.Shared), palette[16..]);
            Assert.Equal(palette, catalog.ReadPalette(9, character, clothing));
        }
    }

    [Fact]
    public void AllTwoHundredNormalizedPreviewsMatchIndependentPixelsIncludingThirtyNineEmptyFrames()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var count = 0;
        var pixels = 0;
        var opaque = 0;
        var empty = 0;
        foreach (var expected in golden.RootElement.GetProperty("rasters").EnumerateArray())
        {
            var frame = I(expected, "frameIndex");
            var character = expected.GetProperty("character").ValueKind == JsonValueKind.Null ? 0 : I(expected, "character");
            var clothing = expected.GetProperty("clothing").ValueKind == JsonValueKind.Null ? 0 : I(expected, "clothing");
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(frame, character, clothing, TestContext.Current.CancellationToken));
            Assert.Equal(I(expected, "width"), image.Width);
            Assert.Equal(I(expected, "height"), image.Height);
            var rgba = Pixels(image);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            Assert.Equal(S(expected, "paletteSha256"), Hash(catalog.ReadPalette(frame, character, clothing)));
            Assert.Equal(S(expected, "tileUploadSha256"), Hash(catalog.ReadTileUpload(frame)));
            var actualOpaque = Enumerable.Range(0, rgba.Length / 4).Count(p => rgba[p * 4 + 3] != 0);
            Assert.Equal(I(expected, "opaquePixels"), actualOpaque);
            if (frame == 1)
            {
                Assert.Equal(new byte[4], rgba);
                Assert.Equal(new Catalog.Bounds(0, 0, 0, 0), catalog.GetFrame(frame).SourceBounds);
                empty++;
            }
            count++;
            pixels += image.Width * image.Height;
            opaque += actualOpaque;
        }
        Assert.Equal(200, count);
        Assert.Equal(48167, pixels);
        Assert.Equal(9727, opaque);
        Assert.Equal(39, empty);
    }

    [Fact]
    public void UnboundFramesPaletteBoundsCancellationAndDefensiveCopiesPreserveCatalogOwnership()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var source = catalog.Frames[0].PieceSource;
        var bytes = catalog.ReadSource(source);
        var palette = catalog.ReadPalette(0);
        var tile = catalog.ReadTileUpload(3);
        var oam = catalog.ReadNormalizedOam(3);
        Array.Clear(rom);
        Array.Fill(catalog.ReadSource(source), (byte)255);
        Array.Fill(catalog.ReadPalette(0), (byte)255);
        Array.Fill(catalog.ReadTileUpload(3), (byte)255);
        Array.Fill(catalog.ReadNormalizedOam(3), (byte)255);
        Assert.Equal(bytes, catalog.ReadSource(source));
        Assert.Equal(palette, catalog.ReadPalette(0));
        Assert.Equal(tile, catalog.ReadTileUpload(3));
        Assert.Equal(oam, catalog.ReadNormalizedOam(3));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(source with { Bytes = source.Bytes + 1 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Source>)catalog.Sources).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Frame>)catalog.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.PaletteContext>)catalog.PaletteContexts).Clear());
        foreach (var frame in new[] { -1, 2, 5, 12, 13, 30, 31, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrame(frame));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadNormalizedOam(frame));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTileUpload(frame));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(frame));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, 13));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, clothing: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, clothing: 3));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(3, 1));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(3, clothing: 1));
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(1, token: cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(3, token: cancelled));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(new byte[10]));
    }

    private static void CheckSource(Catalog catalog, Catalog.Source source, JsonElement expected)
    {
        Assert.Equal(I(expected, "bank"), source.Bank);
        Assert.Equal(I(expected, "address"), source.Address);
        Assert.Equal(I(expected, "romOffset"), source.RomOffset);
        Assert.Equal(I(expected, "bytes"), source.Bytes);
        Assert.Equal(S(expected, "sha256"), source.Sha256);
        Assert.Equal(S(expected, "sourceHex"), Hex(catalog.ReadSource(source)));
        Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
    }
    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2GenericSprites.json")));
    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hex(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(value);
    private static string Hash(ReadOnlySpan<byte> value) => Hex(SHA256.HashData(value));
}
