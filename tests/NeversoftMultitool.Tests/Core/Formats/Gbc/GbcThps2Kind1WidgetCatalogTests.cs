using System.Security.Cryptography;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps2Kind1WidgetCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2Kind1WidgetCatalogTests(TestPaths paths)
{
    [Fact]
    public void BothKind1FramesRetainSourceOwnershipAndSeparateAuthoredFieldsFromNormalizedOriginalOam()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(S(root, "romSha256"), catalog.RomSha256);
        Assert.Equal(new[] { 40, 39 }, catalog.Frames.Select(f => f.FrameIndex));
        var sources = root.GetProperty("sources").EnumerateArray().ToArray();
        Assert.Equal(25, catalog.Sources.Count);
        Assert.Equal(886, catalog.Sources.Sum(s => s.Bytes));
        Assert.Equal(sources.Length, catalog.Sources.Count);
        Assert.Equal(catalog.Sources.Count, catalog.Sources.Select(s => (s.RomOffset, s.Bytes)).Distinct().Count());
        foreach (var source in catalog.Sources)
        {
            var expected = sources.Single(s => I(s, "romOffset") == source.RomOffset && I(s, "bytes") == source.Bytes);
            CheckSource(catalog, source, expected);
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
        foreach (var evidence in catalog.SourceEvidence)
        {
            var expected = sources.Single(s => I(s, "romOffset") == evidence.Source.RomOffset && I(s, "bytes") == evidence.Source.Bytes);
            Assert.Contains(evidence.Role, expected.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        }
        foreach (var expected in root.GetProperty("records").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            var frame = catalog.GetFrame(index);
            Assert.Same(frame, catalog.Frames.Single(f => f.FrameIndex == index));
            Assert.Equal(1, frame.Kind);
            Assert.Equal(I(expected, "initializer"), frame.InitializerIndex);
            CheckSource(catalog, frame.InitializerPointer, expected.GetProperty("initializerPointer"));
            CheckSource(catalog, frame.InitializerSource, expected.GetProperty("initializerSource"));
            CheckSource(catalog, frame.Pointer, expected.GetProperty("pointer"));
            CheckSource(catalog, frame.PieceSource, expected.GetProperty("frame"));
            CheckSource(catalog, frame.Transfer, expected.GetProperty("transfer"));
            CheckSource(catalog, frame.TileUpload, expected.GetProperty("tileUpload"));
            Assert.Equal(I(expected, "objectAddress"), frame.Initial.ObjectAddress);
            Assert.Equal(I(expected, "objectX"), frame.Initial.ObjectX);
            Assert.Equal(I(expected, "objectY"), frame.Initial.ObjectY);
            Assert.Equal(0xC1, frame.Initial.Status);
            Assert.Equal(0, frame.Initial.Flags);
            Assert.True(frame.Initial.ObjectDrawEnabled);
            Assert.Equal(index, frame.Initial.FrameBase);
            Assert.Equal(0, frame.Initial.FrameOffset);
            Assert.Equal(I(expected, "tileAddend"), frame.TileAddend);
            Assert.Equal(I(expected, "paletteAddend"), frame.PaletteAddend);
            Assert.Equal(I(expected, "transferIndex"), frame.TransferIndex);
            Assert.Equal(0, frame.DestinationBank);
            Assert.Equal(I(expected, "destinationAddress"), frame.DestinationAddress);
            var bounds = expected.GetProperty("bounds");
            Assert.Equal(new Catalog.Bounds(I(bounds, "left"), I(bounds, "top"), I(bounds, "width"), I(bounds, "height")), frame.SourceBounds);
            Assert.Equal(0, frame.SourceBounds.SourceAnchorX);
            Assert.Equal(0, frame.SourceBounds.SourceAnchorY);
            Assert.Equal(8, frame.PreviewOamX);
            Assert.Equal(16, frame.PreviewOamY);
            Assert.NotEqual(frame.Initial.ObjectX, frame.PreviewOamX);
            Assert.NotEqual(frame.Initial.ObjectY, frame.PreviewOamY);
            var pieces = expected.GetProperty("pieces").EnumerateArray().ToArray();
            Assert.Equal(pieces.Length, frame.Pieces.Count);
            foreach (var piece in frame.Pieces)
            {
                var p = pieces[piece.Index];
                Assert.Equal(I(p, "sourceX"), piece.SourceX);
                Assert.Equal(I(p, "sourceY"), piece.SourceY);
                Assert.Equal(I(p, "tile"), piece.Tile);
                Assert.Equal(I(p, "attributes"), piece.Attributes);
                Assert.Equal(piece.StoredTile + frame.TileAddend, piece.Tile);
                CheckSource(catalog, piece.TileSource, p.GetProperty("tileSource"));
                Assert.InRange(piece.TileSource.RomOffset, frame.TileUpload.RomOffset,
                    frame.TileUpload.RomOffset + frame.TileUpload.Bytes - 32);
            }
            var call = root.GetProperty("originalCalls").EnumerateArray().Single(c => I(c, "frameIndex") == index);
            Assert.Equal(S(expected, "normalizedOamHex"), Hex(catalog.ReadNormalizedOam(index)));
            Assert.Equal(S(call, "normalizedOamHex"), Hex(catalog.ReadNormalizedOam(index)));
            Assert.Equal(40 - frame.Pieces.Count, I(call, "returnedCapacity"));
        }
        Assert.Equal(2, I(root.GetProperty("totals"), "originalCalls"));
        Assert.Equal(321, I(root.GetProperty("totals"), "originalInstructions"));
        Assert.Equal(0, I(root.GetProperty("totals"), "nativeCalls"));
        Assert.Contains("zero filler", Catalog.InitialFieldsPolicy);
        Assert.Contains("not captured", Catalog.InitialFieldsPolicy);
        Assert.Contains("Global renderer enables", Catalog.VisibilityPolicy);
    }

    [Fact]
    public void BothCompleteUploadPaletteAndPixelResultsMatchTheIndependentWidgetFixture()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(22, Catalog.PaletteIndex);
        Assert.Equal(S(root, "paletteHex"), Hex(catalog.ReadPalette()));
        Assert.Equal(catalog.ReadPalette(), catalog.ReadSource(catalog.Palette));
        var pixels = 0;
        var opaque = 0;
        foreach (var expected in root.GetProperty("rasters").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            var record = root.GetProperty("records").EnumerateArray().Single(r => I(r, "frameIndex") == index);
            Assert.Equal(S(record, "tileUploadHex"), Hex(catalog.ReadTileUpload(index)));
            Assert.Equal(S(expected, "paletteSha256"), Hash(catalog.ReadPalette()));
            Assert.Equal(S(expected, "tileUploadSha256"), Hash(catalog.ReadTileUpload(index)));
            Assert.Equal(S(expected, "normalizedOamSha256"), Hash(catalog.ReadNormalizedOam(index)));
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(index, TestContext.Current.CancellationToken));
            Assert.Equal(I(expected, "width"), image.Width);
            Assert.Equal(I(expected, "height"), image.Height);
            var rgba = Pixels(image);
            Assert.Equal(S(expected, "rgbaHex"), Hex(rgba));
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            var visible = Enumerable.Range(0, rgba.Length / 4).Count(p => rgba[p * 4 + 3] != 0);
            Assert.Equal(I(expected, "opaquePixels"), visible);
            pixels += image.Width * image.Height;
            opaque += visible;
        }
        Assert.Equal(384, pixels);
        Assert.Equal(182, opaque);
    }

    [Fact]
    public void ForeignFramesSourcesCartridgesAndCancellationCannotMutateOwnedAssetData()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var frame = catalog.GetFrame(40);
        var sourceBytes = catalog.ReadSource(frame.PieceSource);
        var palette = catalog.ReadPalette();
        var upload = catalog.ReadTileUpload(40);
        var oam = catalog.ReadNormalizedOam(40);
        Array.Clear(rom);
        Array.Fill(catalog.ReadSource(frame.PieceSource), (byte)255);
        Array.Fill(catalog.ReadPalette(), (byte)255);
        Array.Fill(catalog.ReadTileUpload(40), (byte)255);
        Array.Fill(catalog.ReadNormalizedOam(40), (byte)255);
        Assert.Equal(sourceBytes, catalog.ReadSource(frame.PieceSource));
        Assert.Equal(palette, catalog.ReadPalette());
        Assert.Equal(upload, catalog.ReadTileUpload(40));
        Assert.Equal(oam, catalog.ReadNormalizedOam(40));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Frame>)catalog.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Source>)catalog.Sources).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Piece>)frame.Pieces).Clear());
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(frame.PieceSource with { Bytes = 10 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        foreach (var index in new[] { -1, 0, 1, 38, 41, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrame(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTileUpload(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadNormalizedOam(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(index));
        }
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(40, cancelled));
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
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Kind1Widgets.json")));
    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);
    private static string Hash(ReadOnlySpan<byte> bytes) => Hex(SHA256.HashData(bytes));
}
