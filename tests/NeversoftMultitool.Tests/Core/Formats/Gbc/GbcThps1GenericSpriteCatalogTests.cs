using System.Security.Cryptography;
using System.Text.Json;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps1GenericSpriteCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1GenericSpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void FourGroupZeroFramesRetainOriginalSourceGeometryAndHelperBytes()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(new[] { 7, 8, 9, 10 }, catalog.Frames.Select(frame => frame.FrameIndex));
        Assert.Equal(53, catalog.Sources.Count);
        foreach (var expected in root.GetProperty("sources").EnumerateArray())
        {
            var source = Assert.Single(catalog.Sources.Where(value => value.RomOffset == I(expected, "romOffset") && value.Bytes == I(expected, "bytes")));
            Assert.Equal(I(expected, "bank"), source.Bank);
            Assert.Equal(I(expected, "address"), source.Address);
            Assert.Equal(S(expected, "sha256"), source.Sha256);
            Assert.Equal(S(expected, "sourceHex"), Hex(catalog.ReadSource(source)));
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
        foreach (var evidence in catalog.SourceEvidence)
        {
            Assert.Contains(root.GetProperty("sources").EnumerateArray(), row => I(row, "romOffset") == evidence.Source.RomOffset
                && I(row, "bytes") == evidence.Source.Bytes && row.GetProperty("roles").EnumerateArray().Any(role => role.GetString() == evidence.Role));
        }
        foreach (var expected in root.GetProperty("frames").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            var frame = catalog.GetFrame(index);
            Assert.Same(frame, Assert.Single(catalog.Frames.Where(value => value.FrameIndex == index)));
            Assert.Equal(0, frame.Group);
            Assert.Equal(4, frame.InitializerIndex);
            Assert.Equal(7, frame.FrameBase);
            Assert.Equal(index - 7, frame.FrameOffset);
            Assert.Equal(0x4C, frame.TileAddend);
            Assert.Equal(7, frame.PaletteAddend);
            Assert.Equal(S(expected, "pieceHex"), Hex(catalog.ReadSource(frame.PieceSource)));
            Assert.Equal(I(expected.GetProperty("framePointer"), "romOffset"), frame.Pointer.RomOffset);
            var bounds = expected.GetProperty("sourceBounds");
            Assert.Equal(new Catalog.Bounds(I(bounds, "left"), I(bounds, "top"), I(bounds, "width"), I(bounds, "height")), frame.SourceBounds);
            Assert.Equal(I(expected.GetProperty("objectAnchor"), "x"), frame.PreviewOamX);
            Assert.Equal(I(expected.GetProperty("objectAnchor"), "y"), frame.PreviewOamY);
            Assert.Equal(frame.SourceBounds.SourceAnchorX + 8, frame.PreviewOamX);
            Assert.Equal(frame.SourceBounds.SourceAnchorY + 16, frame.PreviewOamY);
            Assert.Equal(S(expected, "normalizedOamHex"), Hex(catalog.ReadNormalizedOam(index)));
            var call = Assert.Single(root.GetProperty("originalCalls").EnumerateArray().Where(row => I(row, "frameIndex") == index));
            Assert.Equal(40 - frame.PieceCount, I(call, "returnedCapacity"));
            var originalOam = Convert.FromHexString(S(call, "originalOamHex"));
            var beforeOam = Convert.FromHexString(S(call, "beforeOamHex"));
            var normalized = catalog.ReadNormalizedOam(index);
            var used = frame.PieceCount * 4;
            Assert.Equal(originalOam[..used], normalized[..used]);
            Assert.Equal(beforeOam[used..], originalOam[used..]);
            for (var i = used; i < 160; i += 4) Assert.Equal(new byte[] { 240, 0, 0, 0 }, normalized[i..(i + 4)]);
            foreach (var piece in frame.Pieces)
            {
                var expectedPiece = expected.GetProperty("pieces")[piece.Index];
                Assert.Equal(I(expectedPiece, "xOffset"), piece.SourceX);
                Assert.Equal(I(expectedPiece, "yOffset"), piece.SourceY);
                Assert.Equal(I(expectedPiece, "finalTile"), piece.Tile);
                Assert.Equal(7, piece.Attributes);
                Assert.Equal(S(expectedPiece.GetProperty("artworkSource"), "sourceHex"), Hex(catalog.ReadSource(piece.TileSource)));
            }
        }
        Assert.Equal(5, I(root.GetProperty("totals"), "originalCalls"));
        Assert.Equal(754, I(root.GetProperty("totals"), "originalInstructions"));
    }

    [Fact]
    public void FixedPaletteUploadAndFourteenScriptCommandsKeepExactOwnership()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(0x91F7, catalog.InitializerPointer.RomOffset);
        Assert.Equal(0x927F, catalog.InitializerSource.RomOffset);
        Assert.Equal(S(root.GetProperty("initializer"), "hex"), Hex(catalog.ReadSource(catalog.InitializerSource)));
        Assert.Equal(0x9493, catalog.FrameProgramPointer.RomOffset);
        Assert.Equal(0x9676, catalog.FrameProgramSource.RomOffset);
        Assert.Equal(26, catalog.FrameProgramSource.Bytes);
        Assert.Equal(S(root.GetProperty("tileTransfer"), "sourceHex"), Hex(catalog.ReadSource(catalog.TileTransfer)));
        Assert.Equal(S(root.GetProperty("tileArtwork"), "sourceHex"), Hex(catalog.ReadTileUpload()));
        Assert.Equal(S(root, "palette7RawHex"), Hex(catalog.ReadRawPalette()));
        var palette = catalog.ReadPalette();
        Assert.Equal(64, palette.Length);
        Assert.Equal(new byte[56], palette[..56]);
        Assert.Equal(S(root, "palette7EffectiveHex"), Hex(palette[56..]));
        Assert.Equal(14, catalog.FrameProgramCommands.Count);
        var expectedCommands = root.GetProperty("frameProgram").GetProperty("commandRecords");
        for (var index = 0; index < catalog.FrameProgramCommands.Count; index++)
        {
            var command = catalog.FrameProgramCommands[index];
            var expected = expectedCommands[index];
            var raw = Convert.FromHexString(S(expected, "hex"));
            Assert.Equal(I(expected, "address"), command.Address);
            Assert.Equal(I(expected, "opcode"), command.Opcode);
            Assert.Equal(S(expected, "name"), command.Name);
            Assert.Equal(raw.Length == 2 ? raw[1] : (int?)null, command.Operand);
        }
        Assert.Equal(5, catalog.SetupContexts.Count);
        foreach (var setup in catalog.SetupContexts)
        {
            var expected = root.GetProperty("setupContexts")[setup.Level];
            Assert.Equal(I(expected.GetProperty("script"), "romOffset"), setup.Script.RomOffset);
            Assert.Equal(expected.GetProperty("orderedTransfers").EnumerateArray().Select(value => value.GetInt32()), setup.OrderedTransfers);
            Assert.Equal(5, setup.FinalTileOwner);
            Assert.Equal(2, setup.ObjPaletteSelector);
        }
        Assert.Contains("other slots zero", Catalog.PalettePolicy);
        Assert.Contains("draw enable clear", Catalog.VisibilityPolicy);
    }

    [Fact]
    public void FourSourceRastersMatchAndOnlyFrameEightClaimsRetainedObservations()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var pixels = 0;
        var opaque = 0;
        foreach (var expected in golden.RootElement.GetProperty("rasters").EnumerateArray())
        {
            var index = I(expected, "frameIndex");
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(index, TestContext.Current.CancellationToken));
            Assert.Equal(I(expected, "width"), image.Width);
            Assert.Equal(I(expected, "height"), image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            var count = Enumerable.Range(0, rgba.Length / 4).Count(i => rgba[i * 4 + 3] != 0);
            Assert.Equal(I(expected, "opaquePixels"), count);
            Assert.Equal(index == 8 ? 6 : 0, catalog.GetFrame(index).RetainedNativeObservationCount);
            pixels += image.Width * image.Height;
            opaque += count;
        }
        Assert.Equal(1280, pixels);
        Assert.Equal(818, opaque);
        Assert.Equal(0, I(golden.RootElement.GetProperty("totals"), "nativeCallBoundaries"));
        Assert.Equal(984, I(golden.RootElement.GetProperty("totals"), "retainedNativeOpaquePixels"));
    }

    [Fact]
    public void UnboundInputsCancellationAndDefensiveCopiesCannotChangeTheCatalog()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var palette = catalog.ReadPalette();
        var tiles = catalog.ReadTileUpload();
        var oam = catalog.ReadNormalizedOam(7);
        var source = catalog.Frames[0].PieceSource;
        var raw = catalog.ReadSource(source);
        Array.Clear(rom);
        Array.Fill(catalog.ReadPalette(), (byte)255);
        Array.Fill(catalog.ReadTileUpload(), (byte)255);
        Array.Fill(catalog.ReadNormalizedOam(7), (byte)255);
        Array.Fill(catalog.ReadSource(source), (byte)255);
        Assert.Equal(palette, catalog.ReadPalette());
        Assert.Equal(tiles, catalog.ReadTileUpload());
        Assert.Equal(oam, catalog.ReadNormalizedOam(7));
        Assert.Equal(raw, catalog.ReadSource(source));
        foreach (var index in new[] { -1, 0, 6, 11, 49, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrame(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadNormalizedOam(index));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(index));
        }
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(source with { Bytes = source.Bytes + 1 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Frame>)catalog.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Source>)catalog.Sources).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.ProgramCommand>)catalog.FrameProgramCommands).Clear());
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(new byte[3]));
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(7, cancelled));
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1GenericSprites.json")));
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hex(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(value);
    private static string Hash(ReadOnlySpan<byte> value) => Hex(SHA256.HashData(value));
}
