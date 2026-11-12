using System.Security.Cryptography;
using System.Text.Json;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps1Template2SpriteCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1Template2SpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void ExactSourceOwnersPreserveBothCreatorsAndAllFiveSetupBindings()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var fixture = Golden();
        var root = fixture.RootElement;
        Assert.Equal(35, catalog.Sources.Count);
        Assert.Equal(1454, catalog.Sources.Sum(source => source.Bytes));
        foreach (var expected in root.GetProperty("sources").EnumerateArray())
        {
            var source = Assert.Single(catalog.Sources.Where(value => value.RomOffset == I(expected, "romOffset") && value.Bytes == I(expected, "bytes")));
            Assert.Equal(I(expected, "bank"), source.Bank);
            Assert.Equal(I(expected, "address"), source.Address);
            Assert.Equal(S(expected, "sha256"), source.Sha256);
            Assert.Equal(S(expected, "sourceHex"), Hex(catalog.ReadSource(source)));
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
            Assert.Contains(catalog.SourceEvidence, row => row.Source == source && row.Role == S(expected, "role"));
        }
        Assert.Equal("c000060600013001050000", Hex(catalog.ReadSource(catalog.InitializerSource)));
        Assert.Equal("02080e", Hex(catalog.ReadSource(catalog.FrameProgramSource)));
        Assert.Equal(new[] { new Catalog.ProgramCommand(0x5554, 2, 8, "waitObjectUpdates"), new Catalog.ProgramCommand(0x5556, 14, null, "clearObject") }, catalog.FrameProgramCommands);
        Assert.Equal(64, catalog.TileSource.Bytes);
        Assert.Equal(448, catalog.CompleteTileUpload.Bytes);
        Assert.Equal(0x8480, Catalog.DestinationAddress);
        Assert.Equal(0x8300, Catalog.CompleteDestinationAddress);
        Assert.Equal(catalog.ReadSource(catalog.CompleteTileUpload)[384..448], catalog.ReadTileUpload());
        Assert.Equal(S(root, "tileUploadHex"), Hex(catalog.ReadTileUpload()));
        Assert.Equal(S(root, "rawPaletteHex"), Hex(catalog.ReadRawPalette()));
        Assert.Equal(S(root, "paletteHex"), Hex(catalog.ReadPalette()));
        Assert.All(catalog.ReadPalette()[..48], value => Assert.Equal(0, value));
        Assert.All(catalog.ReadPalette()[56..], value => Assert.Equal(0, value));
        foreach (var setup in catalog.SetupContexts)
        {
            var expected = root.GetProperty("setupContexts")[setup.Level];
            Assert.Equal(expected.GetProperty("orderedTransfers").EnumerateArray().Select(value => value.GetInt32()), setup.OrderedTransfers);
            Assert.Equal(I(expected, "finalOwner"), setup.FinalTileOwner);
            Assert.Equal(I(expected, "objPaletteSelector"), setup.ObjPaletteSelector);
            Assert.Equal(0x223E + setup.Level * 28, setup.Script.Address);
        }
        Assert.Equal(5, catalog.SetupContexts.Count);
        Assert.Equal(2, catalog.CreatorSites.Count);
        foreach (var creator in catalog.CreatorSites)
        {
            Assert.Equal(5, creator.Bank);
            var calls = root.GetProperty("creatorCalls").EnumerateArray().Where(row => I(row, "entry") == creator.Fragment.Address).ToArray();
            Assert.Equal(4, calls.Length);
            for (var owner = 0; owner < 4; owner++)
            {
                var call = calls[owner];
                Assert.Equal(owner, I(call, "ownerId"));
                Assert.Equal(creator.BoundedOwnerObjects[owner], I(call, "objectAddress"));
                var after = Convert.FromHexString(S(call, "afterObjectHex"));
                Assert.Equal(owner * 2, after[29]);
                Assert.Equal(creator.ObjectByte31Value, after[31]);
                Assert.Equal(new byte[] { 0xC0, 0, 6, 6, 0 }, after[..5]);
                Assert.Equal(0x30, after[13]);
                Assert.Equal(S(call, "independentObjectHex"), Hex(after));
            }
        }
        Assert.Equal(new[] { 0x5137, 0x5F1A }, catalog.CreatorSites.Select(site => site.CallAddress));
        Assert.Contains("64 consumed bytes", Catalog.TileUploadPolicy);
        Assert.Contains("other slots zero", Catalog.PalettePolicy);
    }

    [Fact]
    public void FrameSixMatchesOriginalOamAndIndependentPixelsWithNoNativeClaim()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var fixture = Golden();
        var root = fixture.RootElement;
        var frame = Assert.Single(catalog.Frames);
        Assert.Same(frame, catalog.GetFrame(6));
        Assert.Equal(0, frame.Group);
        Assert.Equal(6, frame.FrameIndex);
        Assert.Equal(2, frame.InitializerIndex);
        Assert.Equal(6, frame.FrameBase);
        Assert.Equal(0, frame.FrameOffset);
        Assert.Equal(0x30, frame.TileAddend);
        Assert.Equal(6, frame.PaletteAddend);
        Assert.Equal(new Catalog.Bounds(-8, -8, 16, 16), frame.SourceBounds);
        Assert.Equal(8, frame.SourceBounds.SourceAnchorX);
        Assert.Equal(8, frame.SourceBounds.SourceAnchorY);
        Assert.Equal(16, frame.PreviewOamX);
        Assert.Equal(24, frame.PreviewOamY);
        Assert.Equal(new[] { 0x48, 0x4A }, frame.Pieces.Select(piece => piece.Tile));
        Assert.Equal(new[] { 0, 32 }, frame.Pieces.Select(piece => piece.TileOffsetWithinUpload));
        var expectedFrame = root.GetProperty("frames")[0];
        var normalized = catalog.ReadNormalizedOam(6);
        Assert.Equal(S(expectedFrame, "normalizedOamHex"), Hex(normalized));
        var call = root.GetProperty("originalCalls")[0];
        var original = Convert.FromHexString(S(call, "originalOamHex"));
        var before = Convert.FromHexString(S(call, "beforeOamHex"));
        Assert.Equal(original[..8], normalized[..8]);
        Assert.Equal(before[8..], original[8..]);
        for (var offset = 8; offset < 160; offset += 4) Assert.Equal(new byte[] { 240, 0, 0, 0 }, normalized[offset..(offset + 4)]);
        Assert.Equal(38, I(call, "returnedCapacity"));
        using var image = GbcRasterOracle.Image(catalog.RenderFrame(6, TestContext.Current.CancellationToken));
        var rgba = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(rgba);
        Assert.Equal(16, image.Width);
        Assert.Equal(16, image.Height);
        Assert.Equal(S(root.GetProperty("rasters")[0], "rgbaSha256"), Hash(rgba));
        var totals = root.GetProperty("totals");
        Assert.Equal(10, I(totals, "originalCalls"));
        Assert.Equal(1135, I(totals, "originalInstructions"));
        Assert.Equal(176, I(totals, "opaquePixels"));
        Assert.Equal(0, I(totals, "nativeCalls"));
        Assert.Equal(0, I(totals, "nativeFramebuffers"));
    }

    [Fact]
    public void InvalidIdentityCancellationAndCallerMutationCannotChangeTheCatalog()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var expected = catalog.ReadTileUpload();
        Array.Clear(rom);
        Array.Clear(catalog.ReadTileUpload());
        Array.Clear(catalog.ReadPalette());
        Array.Clear(catalog.ReadRawPalette());
        Array.Clear(catalog.ReadNormalizedOam(6));
        Array.Clear(catalog.ReadSource(catalog.InitializerSource));
        Assert.Equal(expected, catalog.ReadTileUpload());
        Assert.Equal(0xC0, catalog.ReadSource(catalog.InitializerSource)[0]);
        Assert.Equal("1008480610104a06", Hex(catalog.ReadNormalizedOam(6)[..8]));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Frame>)catalog.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<int>)catalog.CreatorSites[0].BoundedOwnerObjects)[0] = 0);
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.TileSource with { RomOffset = 0 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        foreach (var invalid in new[] { -1, 0, 7, 255 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrame(invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadNormalizedOam(invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(invalid));
        }
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom.AsSpan(0, 12)));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(6, cancelled.Token));
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Template2Sprites.json")));
    private static int I(JsonElement value, string name) => value.GetProperty(name).GetInt32();
    private static string S(JsonElement value, string name) => value.GetProperty(name).GetString()!;
    private static string Hex(byte[] raw) => Convert.ToHexStringLower(raw);
    private static string Hash(byte[] raw) => Convert.ToHexStringLower(SHA256.HashData(raw));
}
