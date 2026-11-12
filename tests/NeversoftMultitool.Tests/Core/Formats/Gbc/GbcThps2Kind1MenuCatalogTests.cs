using System.Security.Cryptography;
using System.Text.Json;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps2Kind1MenuCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2Kind1MenuCatalogTests(TestPaths paths)
{
    [Fact]
    public void SourceFramesSelectionFieldsAndConditionalProgressPositionsMatchTheIndependentProof()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(S(root, "romSha256"), catalog.RomSha256);
        Assert.Equal(Enumerable.Range(25, 13).Concat(new[] { 41, 42 }), catalog.Frames.Select(f => f.FrameIndex));
        Assert.Equal(190, catalog.Sources.Count);
        Assert.Equal(8728, catalog.Sources.Sum(s => s.Bytes));
        var expectedSources = root.GetProperty("sources").EnumerateArray().ToDictionary(Key);
        Assert.Equal(expectedSources.Keys.Order(), catalog.Sources.Select(s => (s.RomOffset, s.Bytes)));
        foreach (var source in catalog.Sources)
        {
            CheckSource(catalog, expectedSources[(source.RomOffset, source.Bytes)], source);
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
        Assert.Equal(24, catalog.SourceEvidence.Count);
        foreach (var row in catalog.SourceEvidence)
            Assert.Contains(row.Role, expectedSources[(row.Source.RomOffset, row.Source.Bytes)]
                .GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        foreach (var expected in root.GetProperty("records").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            var frame = catalog.GetFrame(index);
            Assert.Same(frame, catalog.Frames.Single(f => f.FrameIndex == index));
            Assert.Equal(1, frame.Kind);
            Assert.Equal(S(expected, "family") == "optionsMenu" ? Catalog.Family.Options : Catalog.Family.Progress, frame.Family);
            Assert.Equal(I(expected, "initializerIndex"), frame.InitializerIndex);
            CheckSource(catalog, expected.GetProperty("initializer").GetProperty("pointer"), frame.InitializerPointer);
            CheckSource(catalog, expected.GetProperty("initializer").GetProperty("source"), frame.InitializerSource);
            CheckSource(catalog, expected.GetProperty("pointer"), frame.Pointer);
            CheckSource(catalog, expected.GetProperty("frame"), frame.PieceSource);
            Assert.Equal(I(expected, "tileAddend"), frame.TileAddend);
            Assert.Equal(I(expected, "paletteAddend"), frame.PaletteAddend);
            var context = expected.GetProperty("context");
            Assert.Equal(OptionalInt(context, "frameBase") ?? index, frame.FrameBase);
            Assert.Equal(OptionalInt(context, "frameOffset") ?? 0, frame.FrameOffset);
            Assert.Equal(OptionalString(context, "menu"), frame.Context.Menu);
            Assert.Equal(OptionalBool(context, "header"), frame.Context.Header);
            Assert.Equal(OptionalBool(context, "selected"), frame.Context.Selected);
            Assert.Equal(I(context, "objectX"), frame.Context.ObjectX);
            Assert.Equal(OptionalInt(context, "objectY"), frame.Context.ObjectY);
            if (context.TryGetProperty("objectYSource", out var ySource))
                CheckSource(catalog, ySource, Assert.IsType<Catalog.Source>(frame.Context.ObjectYSource));
            else Assert.Null(frame.Context.ObjectYSource);
            var bounds = expected.GetProperty("sourceBounds");
            Assert.Equal(new Catalog.Bounds(I(bounds, "left"), I(bounds, "top"), I(bounds, "width"), I(bounds, "height")), frame.SourceBounds);
            Assert.Equal(I(expected.GetProperty("sourceAnchor"), "x"), frame.SourceBounds.SourceAnchorX);
            Assert.Equal(I(expected.GetProperty("sourceAnchor"), "y"), frame.SourceBounds.SourceAnchorY);
            Assert.Equal(I(expected.GetProperty("previewOamOrigin"), "x"), frame.PreviewOamX);
            Assert.Equal(I(expected.GetProperty("previewOamOrigin"), "y"), frame.PreviewOamY);
            Assert.Equal(frame.SourceBounds.Width, frame.PreviewWidth);
            Assert.Equal(frame.SourceBounds.Height, frame.PreviewHeight);
            Assert.Equal(I(expected, "maxScanlineCandidates"), frame.MaxScanlineCandidates);
            Assert.Equal(index == 41 ? 4 : 0, frame.RetainedDataPlaneObservationCount);
            Assert.InRange(frame.MaxScanlineCandidates, 1, 10);
        }
        Assert.Null(catalog.GetFrame(25).Context.Selected);
        Assert.Equal(0, catalog.GetFrame(25).PaletteAddend);
        Assert.Equal(10, catalog.GetFrame(35).MaxScanlineCandidates);
        Assert.Contains("WRAM/VRAM data only", Catalog.VisibilityPolicy);
        Assert.Contains("unreferenced VRAM bytes are zero", Catalog.PreviewPolicy);
    }

    [Fact]
    public void EveryPieceKeepsTheLastPhysicalTransferOwnerAcrossBothVramBanks()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(2, catalog.Families.Count);
        foreach (var binding in catalog.Families)
        {
            var family = root.GetProperty("families").EnumerateArray().Single(f =>
                S(f, "name") == (binding.Family == Catalog.Family.Options ? "optionsMenu" : "progressMarkers"));
            CheckSource(catalog, family.GetProperty("script"), binding.Script);
            CheckSource(catalog, family.GetProperty("palettePointer"), binding.PalettePointer);
            CheckSource(catalog, family.GetProperty("palette"), binding.PaletteSource);
            Assert.Equal(I(family, "paletteIndex"), binding.PaletteIndex);
            Assert.Equal(family.GetProperty("orderedTransferIndices").EnumerateArray().Select(v => v.GetInt32()),
                binding.SetupTransfers.Select(t => t.Index));
            var owners = Enumerable.Repeat(-1, 16384).ToArray();
            foreach (var transfer in binding.SetupTransfers)
            {
                var original = family.GetProperty("setupTransfers").EnumerateArray().Single(t => I(t, "index") == transfer.Index);
                CheckSource(catalog, original.GetProperty("descriptor"), transfer.Descriptor);
                Assert.Equal(I(original, "destinationBank"), transfer.DestinationBank);
                Assert.Equal(I(original, "destinationAddress"), transfer.DestinationAddress);
                var descriptor = Convert.FromHexString(S(original.GetProperty("descriptor"), "sourceHex"));
                Assert.Equal(descriptor[0] * 16, transfer.UploadBytes);
                var start = I(original, "destinationBank") * 8192 + I(original, "destinationAddress") - 0x8000;
                Array.Fill(owners, transfer.Index, start, descriptor[0] * 16);
                var owned = family.GetProperty("ownedUploads").EnumerateArray().Where(t => I(t, "index") == transfer.Index).ToArray();
                if (owned.Length == 0) Assert.Null(transfer.TileSource);
                else CheckSource(catalog, Assert.Single(owned).GetProperty("tileSource"), Assert.IsType<Catalog.Source>(transfer.TileSource));
            }
            foreach (var frame in catalog.Frames.Where(f => f.Family == binding.Family))
            {
                var expected = root.GetProperty("records").EnumerateArray().Single(r => I(r, "frameIndex") == frame.FrameIndex);
                var transfer = binding.SetupTransfers.Single(t => t.Index == frame.TransferIndex);
                Assert.Equal(transfer.Descriptor, frame.Transfer);
                Assert.Equal(transfer.TileSource, frame.TileUpload);
                Assert.Equal(transfer.DestinationBank, frame.DestinationBank);
                Assert.Equal(transfer.DestinationAddress, frame.DestinationAddress);
                Assert.Equal(binding.PaletteIndex, frame.PaletteIndex);
                Assert.Equal(binding.PalettePointer, frame.PalettePointer);
                Assert.Equal(binding.PaletteSource, frame.PaletteSource);
                Assert.Equal(expected.GetProperty("pieces").GetArrayLength(), frame.PieceCount);
                foreach (var piece in frame.Pieces)
                {
                    var p = expected.GetProperty("pieces")[piece.Index];
                    Assert.Equal(I(p, "sourceX"), piece.SourceX);
                    Assert.Equal(I(p, "sourceY"), piece.SourceY);
                    Assert.Equal(I(p, "tile"), piece.Tile);
                    Assert.Equal(I(p, "attributes"), piece.Attributes);
                    Assert.Equal(I(p, "transferIndex"), frame.TransferIndex);
                    Assert.Equal(I(p, "destinationBank"), frame.DestinationBank);
                    CheckSource(catalog, p.GetProperty("tileSource"), piece.TileSource);
                    var at = I(p, "destinationBank") * 8192 + I(p, "destinationAddress") - 0x8000;
                    Assert.All(owners[at..(at + 32)], owner => Assert.Equal(frame.TransferIndex, owner));
                    Assert.Equal(catalog.ReadSource(piece.TileSource), catalog.ReadTileUpload(frame.FrameIndex)
                        .AsSpan(piece.TileSource.RomOffset - frame.TileUpload.RomOffset, 32).ToArray());
                }
            }
        }
        Assert.Equal(new[] { 34, 35, 36, 37 }, catalog.Frames.Where(f => f.DestinationBank == 1).Select(f => f.FrameIndex));
    }

    [Fact]
    public void AllFifteenOamLayoutsAndRastersMatchOriginalCallsAndIndependentPixels()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        var pixels = 0; var opaque = 0;
        foreach (var raster in root.GetProperty("rasters").EnumerateArray())
        {
            var index = I(raster, "frameIndex");
            var frame = catalog.GetFrame(index);
            var expected = root.GetProperty("records").EnumerateArray().Single(r => I(r, "frameIndex") == index);
            var call = root.GetProperty("originalCalls").EnumerateArray().Single(r => I(r, "frameIndex") == index);
            var oam = catalog.ReadNormalizedOam(index);
            Assert.Equal(S(expected, "normalizedOamHex"), Hex(oam));
            Assert.Equal(S(raster, "normalizedOamSha256"), Hash(oam));
            Assert.Equal(S(raster, "paletteSha256"), Hash(catalog.ReadPalette(index)));
            Assert.Equal(40 - frame.PieceCount, I(call, "returnedCapacity"));
            var used = frame.PieceCount * 4;
            Assert.Equal(Convert.FromHexString(S(call, "independentEmittedHex")), oam[..used]);
            var original = Convert.FromHexString(S(call, "originalOamHex"));
            Assert.Equal(original[..used], oam[..used]);
            Assert.Equal(Convert.FromHexString(S(call, "beforeOamHex"))[used..], original[used..]);
            for (var p = used; p < 160; p += 4) Assert.Equal(new byte[] { 240, 0, 0, 0 }, oam[p..(p + 4)]);
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(index, TestContext.Current.CancellationToken));
            Assert.Equal((I(raster, "width"), I(raster, "height")), (image.Width, image.Height));
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(S(raster, "rgbaHex"), Hex(rgba));
            Assert.Equal(S(raster, "rgbaSha256"), Hash(rgba));
            var visible = Enumerable.Range(0, rgba.Length / 4).Count(p => rgba[p * 4 + 3] != 0);
            Assert.Equal(I(raster, "opaquePixels"), visible);
            pixels += image.Width * image.Height; opaque += visible;
        }
        Assert.Equal(13824, pixels);
        Assert.Equal(3626, opaque);
        Assert.Equal(15, I(root.GetProperty("totals"), "originalCalls"));
        Assert.Equal(8013, I(root.GetProperty("totals"), "originalInstructions"));
        Assert.Equal(0, I(root.GetProperty("totals"), "nativeCalls"));
    }

    [Fact]
    public void UnboundInputsAndMutationCannotChangeTheImmutableMenuProjection()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var frame = catalog.GetFrame(35);
        var palette = catalog.ReadPalette(35); var tiles = catalog.ReadTileUpload(35);
        var oam = catalog.ReadNormalizedOam(35); var source = catalog.ReadSource(frame.PieceSource);
        Array.Clear(rom);
        Array.Fill(catalog.ReadPalette(35), (byte)255); Array.Fill(catalog.ReadTileUpload(35), (byte)255);
        Array.Fill(catalog.ReadNormalizedOam(35), (byte)255); Array.Fill(catalog.ReadSource(frame.PieceSource), (byte)255);
        Assert.Equal(palette, catalog.ReadPalette(35)); Assert.Equal(tiles, catalog.ReadTileUpload(35));
        Assert.Equal(oam, catalog.ReadNormalizedOam(35)); Assert.Equal(source, catalog.ReadSource(frame.PieceSource));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Frame>)catalog.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Source>)catalog.Sources).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Piece>)frame.Pieces).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.FamilyBinding>)catalog.Families).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.TransferBinding>)catalog.Families[0].SetupTransfers).Clear());
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(frame.PieceSource with { Bytes = 1 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        foreach (var index in new[] { -1, 0, 24, 38, 39, 40, 43, 91, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrame(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTileUpload(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadNormalizedOam(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(index));
        }
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(35, cancelled));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(new byte[3]));
    }

    private static void CheckSource(Catalog catalog, JsonElement expected, Catalog.Source actual)
    {
        Assert.Equal(I(expected, "bank"), actual.Bank); Assert.Equal(I(expected, "address"), actual.Address);
        Assert.Equal(I(expected, "romOffset"), actual.RomOffset); Assert.Equal(I(expected, "bytes"), actual.Bytes);
        Assert.Equal(S(expected, "sha256"), actual.Sha256);
        Assert.Equal(S(expected, "sourceHex"), Hex(catalog.ReadSource(actual)));
    }
    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Kind1Menus.json")));
    private static (int, int) Key(JsonElement source) => (I(source, "romOffset"), I(source, "bytes"));
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static int? OptionalInt(JsonElement value, string key) => value.TryGetProperty(key, out var p) ? p.GetInt32() : null;
    private static bool? OptionalBool(JsonElement value, string key) => value.TryGetProperty(key, out var p) ? p.GetBoolean() : null;
    private static string? OptionalString(JsonElement value, string key) => value.TryGetProperty(key, out var p) ? p.GetString() : null;
    private static string Hex(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(raw);
    private static string Hash(ReadOnlySpan<byte> raw) => Hex(SHA256.HashData(raw));
}
