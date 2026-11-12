using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3SpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void All3392SourceFramesInFourOrientationsMatchIndependentRastersAndAnchors()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden("GbcThps3Sprites.json");
        Assert.Equal(6, catalog.Contexts.Count);
        Assert.Equal(GbcThps3SpriteCatalog.SupportedSha256, golden.RootElement.GetProperty("romSha256").GetString());
        var cases = 0;
        long pixels = 0;
        foreach (var context in catalog.Contexts)
        {
            var expected = golden.RootElement.GetProperty("contexts")[context.Index];
            Assert.Equal(context.Index, context.GroupIndex);
            Assert.Equal($"group_{context.Index:D2}", context.Name);
            Assert.Equal(context.Index < 2, context.SupportsPlayerPalette);
            Assert.Equal(expected.GetProperty("frames").GetArrayLength(), context.FrameCount);
            foreach (var frame in context.Frames)
            {
                var reference = expected.GetProperty("frames")[frame.Index];
                Assert.Equal(frame.Index, frame.SourceFrameIndex);
                Assert.Equal($"frame_{frame.Index:D4}", frame.Name);
                Assert.Equal(4, frame.Layouts.Count);
                foreach (var raster in reference.GetProperty("rasters").EnumerateArray())
                {
                    var flip = raster.GetProperty("flip").GetByte();
                    var layout = catalog.GetLayout(context.Index, frame.Index, flip);
                    AssertLayout(raster, layout);
                    using var image = GbcRasterOracle.Image(flip == 0
                        ? catalog.RenderFrame(context.Index, frame.Index, TestContext.Current.CancellationToken) : catalog.RenderFrameTransformed(context.Index, frame.Index, flip, token: TestContext.Current.CancellationToken));
                    Assert.Equal(layout.PixelWidth, image.Width);
                    Assert.Equal(layout.PixelHeight, image.Height);
                    Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
                    if (flip == 0)
                    {
                        Assert.Equal(layout.PixelWidth, frame.PixelWidth);
                        Assert.Equal(layout.PixelHeight, frame.PixelHeight);
                        Assert.Equal(layout.MinimumOamOffsetX, frame.MinimumOamOffsetX);
                        Assert.Equal(layout.MinimumOamOffsetY, frame.MinimumOamOffsetY);
                        Assert.Equal(layout.PixelOriginOffsetX, frame.PixelOriginOffsetX);
                        Assert.Equal(layout.PixelOriginOffsetY, frame.PixelOriginOffsetY);
                        Assert.Equal(layout.ObjectAnchorX, frame.ObjectAnchorX);
                        Assert.Equal(layout.ObjectAnchorY, frame.ObjectAnchorY);
                    }

                    cases++;
                    pixels += image.Width * image.Height;
                }
            }
        }

        Assert.Equal(13568, cases);
        Assert.Equal(golden.RootElement.GetProperty("rasterCases").GetInt32() - 270, cases);
        Assert.Equal(golden.RootElement.GetProperty("independentPixels").GetInt64() - 270 * 24 * 32, pixels);
    }

    [Fact]
    public void All3362SparseAnd27RawArtOwnersPreserveExactOriginalAndDecodedBytes()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden("GbcThps3Sprites.json");
        var compressed = 0;
        var raw = 0;
        var unique = new HashSet<(int Offset, int Bytes)>();
        foreach (var context in catalog.Contexts.Take(5))
        {
            foreach (var frame in context.Frames)
            {
                var expected = golden.RootElement.GetProperty("contexts")[context.Index].GetProperty("frames")[frame.Index];
                var template = frame.Reference.Template!;
                var art = frame.Reference.Art!;
                var expectedArt = expected.GetProperty("art");
                Assert.Equal(expected.GetProperty("bank").GetByte(), template.Source.Bank);
                Assert.Equal(expected.GetProperty("address").GetUInt16(), template.Source.Address);
                Assert.Equal(expected.GetProperty("bytes").GetInt32(), template.Source.Bytes);
                Assert.Equal(expected.GetProperty("sha256").GetString(), template.Source.Sha256);
                Assert.Equal(template.Source.Sha256, Hash(catalog.ReadFrameSource(context.Index, frame.Index)));
                Assert.Equal(expected.GetProperty("pieceCount").GetInt32(), template.PieceCount);
                Assert.Equal(8 + 3 * template.PieceCount, template.Source.Bytes);
                Assert.Equal(expectedArt.GetProperty("bank").GetByte(), art.StoredSource.Bank);
                Assert.Equal(expectedArt.GetProperty("address").GetUInt16(), art.StoredSource.Address);
                Assert.Equal(template.ArtBank, art.StoredSource.Bank);
                Assert.Equal(template.ArtAddress, art.StoredSource.Address);
                Assert.Equal(expectedArt.GetProperty("romOffset").GetInt32(), art.StoredSource.RomOffset);
                Assert.Equal(expectedArt.GetProperty("storedBytes").GetInt32(), art.StoredSource.Bytes);
                Assert.Equal(expectedArt.GetProperty("storedSha256").GetString(), art.StoredSource.Sha256);
                Assert.Equal(art.StoredSource.Sha256, Hash(catalog.ReadStoredArt(context.Index, frame.Index)));
                Assert.Equal(expectedArt.GetProperty("compressed").GetBoolean(), art.IsCompressed);
                Assert.Equal(expectedArt.GetProperty("decodedBytes").GetInt32(), art.DecodedBytes);
                Assert.Equal(expectedArt.GetProperty("decodedSha256").GetString(), art.DecodedSha256);
                var decoded = catalog.ReadDecodedArt(context.Index, frame.Index);
                Assert.Equal(template.PieceCount * 32, decoded.Length);
                Assert.Equal(art.DecodedBytes, decoded.Length);
                Assert.Equal(art.DecodedSha256, Hash(decoded));
                unique.Add((art.StoredSource.RomOffset, art.StoredSource.Bytes));
                if (art.IsCompressed)
                {
                    Assert.Equal(template.PieceCount * 4, art.FlagGroups);
                    compressed++;
                }
                else
                {
                    Assert.Equal(0, art.FlagGroups);
                    Assert.Equal(catalog.ReadStoredArt(context.Index, frame.Index), decoded);
                    raw++;
                }
            }
        }

        Assert.Equal(3362, compressed);
        Assert.Equal(27, raw);
        Assert.Equal(3389, unique.Count);
    }

    [Fact]
    public void EveryPointerBoundsByteAndPieceTripleMatchesIndependentSourceDigest()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden("GbcThps3SpriteSources.json");
        using var pointerStream = new MemoryStream();
        using var templateStream = new MemoryStream();
        using var pointers = new BinaryWriter(pointerStream);
        using var templates = new BinaryWriter(templateStream);
        Assert.Equal(7, catalog.Groups.Count);
        Assert.Equal(3392, catalog.Templates.Count);
        Assert.Equal(29781, catalog.Templates.Sum(template => template.PieceCount));
        foreach (var group in catalog.Groups)
        {
            var expected = golden.RootElement.GetProperty("groups")[group.Index];
            Assert.Equal(expected.GetProperty("count").GetInt32(), group.FramePointerCount);
            Assert.Equal(expected.GetProperty("end").GetUInt16(), group.StructuralEndAddress);
            AssertSource(expected.GetProperty("root"), group.RootPointer, catalog.ReadSource(group.RootPointer));
            AssertSource(expected.GetProperty("source"), group.Table, catalog.ReadSource(group.Table));
            Assert.Equal(group.Table.Address + group.Table.Bytes, group.StructuralEndAddress);
            Assert.Equal(group.Index < 6, group.IsRenderable);
            if (group.Index < 5)
            {
                AssertSource(expected.GetProperty("compressionSelector"), group.CompressionSelector!,
                    catalog.ReadSource(group.CompressionSelector!));
                Assert.Equal(expected.GetProperty("compressionFlag").GetByte(), group.CompressionFlag);
            }
            else
            {
                Assert.Null(group.CompressionSelector);
                Assert.Null(group.CompressionFlag);
            }

            foreach (var reference in group.Frames)
            {
                var pointer = catalog.ReadFramePointer(group.Index, reference.Index);
                Assert.Equal(reference.Bank, pointer[0]);
                Assert.Equal(reference.Address, BinaryPrimitives.ReadUInt16LittleEndian(pointer.AsSpan(1)));
                Assert.Equal(group.Table.RomOffset + reference.Index * 3, reference.Pointer.RomOffset);
                pointers.Write(reference.Pointer.RomOffset);
                pointers.Write(pointer);
                if (reference.Template is not { } template)
                {
                    continue;
                }

                templates.Write((byte)group.Index);
                templates.Write((ushort)reference.Index);
                templates.Write(template.BoundsBytes.ToArray());
                templates.Write((byte)template.PieceCount);
                foreach (var piece in template.Pieces)
                {
                    templates.Write(piece.X);
                    templates.Write(piece.Y);
                    templates.Write(piece.PaletteSelector);
                    Assert.Equal(unchecked((sbyte)piece.X), piece.SignedX);
                    Assert.Equal(piece.PaletteSelector & 1, piece.PaletteIndex);
                }
            }
        }

        AssertDigest(golden.RootElement.GetProperty("pointerDigest"), pointerStream.ToArray());
        AssertDigest(golden.RootElement.GetProperty("templateDigest"), templateStream.ToArray());
    }

    [Fact]
    public void AllGroupAnd135PlayerPalettesKeepRawTriplesSeparateFromTransparentPlaceholders()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var source = LoadGolden("GbcThps3SpriteSources.json");
        using var golden = LoadGolden("GbcThps3Sprites.json");
        foreach (var group in catalog.Groups)
        {
            var expected = source.RootElement.GetProperty("groups")[group.Index].GetProperty("palette");
            AssertSource(expected.GetProperty("root"), group.Palette.RootPointer,
                catalog.ReadSource(group.Palette.RootPointer));
            Assert.Equal(expected.GetProperty("bank").GetByte(), group.Palette.Bank);
            Assert.Equal(expected.GetProperty("address").GetUInt16(), group.Palette.Address);
            if (group.Index == 6)
            {
                continue;
            }

            var raw = catalog.ReadGroupPaletteSource(group.Index);
            AssertSource(expected.GetProperty("source"), group.Palette.StoredSource!, raw);
            Assert.Equal(expected.GetProperty("rawHex").GetString(), Convert.ToHexStringLower(raw));
            Assert.Equal(expected.GetProperty("count").GetInt32(), group.Palette.PaletteCount);
            var packed = Convert.FromHexString(expected.GetProperty("packedHex").GetString()!);
            Assert.Equal(Hash(packed), group.Palette.PackedSha256);
            if (group.Index < 6)
            {
                Assert.Equal(packed, catalog.ReadPalette(group.Index));
            }
        }

        Assert.Equal(135, catalog.PlayerPaletteVariants.Count);
        var cases = 0;
        foreach (var variant in catalog.PlayerPaletteVariants)
        {
            var index = variant.MenuLevelIndex * 15 + variant.CharacterIndex;
            var expected = golden.RootElement.GetProperty("playerPaletteVariants")[index];
            var expectedSource = source.RootElement.GetProperty("playerPalettes")[index];
            var raw = catalog.ReadPlayerPaletteSource(variant.MenuLevelIndex, variant.CharacterIndex);
            AssertSource(expectedSource.GetProperty("source"), variant.Source, raw);
            Assert.Equal(expectedSource.GetProperty("initialPlayerGroupIndex").GetInt32(),
                variant.InitialPlayerGroupIndex);
            AssertSource(expectedSource.GetProperty("initialPlayerGroupSelectorSource"),
                variant.InitialPlayerGroupSelectorSource,
                catalog.ReadSource(variant.InitialPlayerGroupSelectorSource));
            Assert.Equal(expected.GetProperty("rawHex").GetString(), Convert.ToHexStringLower(raw));
            Assert.Equal(expected.GetProperty("sha256").GetString(), Hash(raw));
            var packed = catalog.ReadPalette(0, variant.CharacterIndex, variant.MenuLevelIndex);
            Assert.Equal(expectedSource.GetProperty("packedHex").GetString(), Convert.ToHexStringLower(packed));
            Assert.Equal(16, packed.Length);
            Assert.Equal(new byte[] { 0, 0 }, packed[..2]);
            Assert.Equal(new byte[] { 0, 0 }, packed[8..10]);
            Assert.Equal(variant.PackedSha256, Hash(packed));
            Assert.Equal(packed, catalog.ReadPalette(1, variant.CharacterIndex, variant.MenuLevelIndex));
            foreach (var raster in expected.GetProperty("rasters").EnumerateArray())
            {
                using var image = GbcRasterOracle.Image(catalog.RenderFrameTransformed(raster.GetProperty("group").GetInt32(), raster.GetProperty("frame").GetInt32(), characterIndex: variant.CharacterIndex, menuLevelIndex: variant.MenuLevelIndex, token: TestContext.Current.CancellationToken));
                Assert.Equal(raster.GetProperty("width").GetInt32(), image.Width);
                Assert.Equal(raster.GetProperty("height").GetInt32(), image.Height);
                Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
                cases++;
            }
        }

        Assert.Equal(270, cases);
    }

    [Fact]
    public void EverySourceTableAndInstructionEvidenceWindowRetainsIndependentBytes()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden("GbcThps3SpriteSources.json");
        Assert.Equal(21, catalog.SourceTables.Count);
        var expectedTables = golden.RootElement.GetProperty("sourceTables");
        for (var index = 0; index < catalog.SourceTables.Count; index++)
        {
            var actual = catalog.SourceTables[index];
            var expected = expectedTables[index];
            Assert.Equal(expected.GetProperty("role").GetString(), actual.Role);
            Assert.Equal(expected.GetProperty("recordBytes").GetInt32(), actual.RecordBytes);
            Assert.Equal(expected.GetProperty("recordCount").GetInt32(), actual.RecordCount);
            AssertSource(expected.GetProperty("source"), actual.Source, catalog.ReadSource(actual.Source));
        }

        Assert.Equal(12, catalog.Evidence.Count);
        for (var index = 0; index < catalog.Evidence.Count; index++)
        {
            var actual = catalog.Evidence[index];
            var expected = golden.RootElement.GetProperty("evidence")[index];
            Assert.Equal(expected.GetProperty("role").GetString(), actual.Role);
            var data = catalog.ReadSource(actual.Source);
            AssertSource(expected.GetProperty("source"), actual.Source, data);
            Assert.Equal(expected.GetProperty("rawHex").GetString(), Convert.ToHexStringLower(data));
        }

        Assert.Equal(9, catalog.PlayerPaletteTables.Count);
        foreach (var table in catalog.PlayerPaletteTables)
        {
            var expected = golden.RootElement.GetProperty("playerPaletteTables")[table.MenuLevelIndex];
            AssertSource(expected.GetProperty("pointer"), table.Pointer, catalog.ReadSource(table.Pointer));
            AssertSource(expected.GetProperty("source"), table.Source, catalog.ReadSource(table.Source));
            Assert.Equal(18, table.RecordBytes);
            Assert.Equal(15, table.RecordCount);
        }
    }

    [Fact]
    public void BalanceFramesKeepSharedUploadOwnershipAndRuntimeTextRemainsSeparate()
    {
        var catalog = GbcThps3SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden("GbcThps3SpriteSources.json");
        using var artGolden = LoadGolden("GbcThps3SpriteExport.json");
        var balance = artGolden.RootElement.GetProperty("balanceSource");
        var upload = catalog.ReadBalanceUpload();
        Assert.Equal(160, upload.Length);
        Assert.Equal(balance.GetProperty("decodedSha256").GetString(), Hash(upload));
        AssertSource(balance.GetProperty("storedSource"), catalog.BalanceUpload.StoredSource,
            catalog.ReadSource(catalog.BalanceUpload.StoredSource));
        Assert.Equal("thps3-0e2a", catalog.BalanceUpload.Codec);
        Assert.Equal(1, catalog.BalanceUpload.VramBank);
        Assert.Equal(0x8760, catalog.BalanceUpload.VramAddress);
        foreach (var pair in new[]
                 {
                     (catalog.BalanceUpload.Loader, "loader"), (catalog.BalanceUpload.Initializer, "initializer"),
                     (catalog.BalanceUpload.ActorConstructor, "actorConstructor")
                 })
        {
            AssertSource(balance.GetProperty(pair.Item2), pair.Item1, catalog.ReadSource(pair.Item1));
        }

        Assert.Equal(3, catalog.Groups[5].FramePointerCount);
        foreach (var frame in catalog.Groups[5].Frames)
        {
            var expected = golden.RootElement.GetProperty("groups")[5].GetProperty("inspectionFrames")[frame.Index];
            Assert.False(frame.IsRuntime);
            Assert.True(frame.HasSourceArt);
            Assert.NotNull(frame.Art);
            var binding = balance.GetProperty("frames")[frame.Index];
            var art = frame.Art;
            var slice = art.SharedSlice!;
            Assert.Same(catalog.BalanceUpload, slice.Upload);
            Assert.Equal(catalog.BalanceUpload.StoredSource, art.StoredSource);
            Assert.Equal("thps3-0e2a", art.Codec);
            Assert.True(art.IsCompressed);
            Assert.Equal(0, art.FlagGroups);
            Assert.Equal(binding.GetProperty("decodedOffset").GetInt32(), slice.DecodedOffset);
            Assert.Equal(binding.GetProperty("decodedBytes").GetInt32(), slice.DecodedBytes);
            Assert.Equal(binding.GetProperty("nativeTileBase").GetByte(), slice.NativeInitialTileBase);
            Assert.Equal(frame.Index == 1 ? 32 : 0, slice.NativeInitialObjectFlip);
            Assert.Equal(binding.GetProperty("decodedSha256").GetString(), art.DecodedSha256);
            Assert.Equal(upload.AsSpan(slice.DecodedOffset, slice.DecodedBytes).ToArray(),
                catalog.ReadDecodedArt(5, frame.Index));
            Assert.Equal(catalog.ReadSource(catalog.BalanceUpload.StoredSource), catalog.ReadStoredArt(5, frame.Index));
            Assert.NotNull(frame.Template);
            Assert.Equal(0, frame.Template.ArtBank);
            Assert.Equal(0, frame.Template.ArtAddress);
            Assert.Equal(expected.GetProperty("sha256").GetString(), Hash(catalog.ReadFrameSource(5, frame.Index)));
        }

        Assert.Single(catalog.Groups[6].Frames);
        var runtime = catalog.Groups[6].Frames[0];
        Assert.True(runtime.IsRuntime);
        Assert.False(runtime.HasSourceArt);
        Assert.Null(runtime.Template);
        Assert.Null(runtime.Art);
        Assert.Equal(0xD74B, runtime.Address);
        Assert.Equal("004bd7", Convert.ToHexStringLower(catalog.ReadFramePointer(6, 0)));
        Assert.Equal(0xD76B, catalog.Groups[6].Palette.Address);
        Assert.Null(catalog.Groups[6].Palette.StoredSource);
        Assert.Null(catalog.Groups[6].Palette.PaletteCount);
        Assert.Throws<InvalidOperationException>(() => catalog.ReadFrameSource(6, 0));
        Assert.Throws<InvalidOperationException>(() => catalog.ReadGroupPaletteSource(6));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(6, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedArt(5, 3));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(5, 0, 0));
        Array.Fill(upload, (byte)0);
        Assert.Equal(balance.GetProperty("decodedSha256").GetString(), Hash(catalog.ReadBalanceUpload()));
    }

    [Fact]
    public void SnapshotSourceMembershipSelectorBoundsAndCancellationAreEnforced()
    {
        Assert.False(GbcThps3SpriteCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps3SpriteCatalog.Load([], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps3SpriteCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.RenderFrameTransformed(0, 0, 0x60, 14, 8, TestContext.Current.CancellationToken));
        var hash = Hash(Pixels(before));
        var unregistered = new GbcThps3SpriteCatalog.Source(0, 0x100, 0x100, 4, Hash(rom.AsSpan(0x100, 4).ToArray()));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(unregistered));
        Assert.Throws<ArgumentException>(() =>
            catalog.ReadSource(catalog.SourceTables[0].Source with { Sha256 = "incorrect" }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Array.Fill(rom, (byte)0);
        Assert.False(GbcThps3SpriteCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps3SpriteCatalog.Load(rom, TestContext.Current.CancellationToken));
        byte[][] copies =
        [
            catalog.ReadFramePointer(0, 0), catalog.ReadFrameSource(0, 0),
            catalog.ReadStoredArt(0, 0), catalog.ReadDecodedArt(0, 0), catalog.ReadGroupPaletteSource(0),
            catalog.ReadPlayerPaletteSource(8, 14), catalog.ReadPalette(0, 14, 8),
            catalog.ReadSource(catalog.SourceTables[0].Source), catalog.ReadBalanceUpload(),
            catalog.ReadDecodedArt(5, 1)
        ];
        foreach (var copy in copies)
        {
            Array.Fill(copy, (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.RenderFrameTransformed(0, 0, 0x60, 14, 8, TestContext.Current.CancellationToken));
        Assert.Equal(hash, Hash(Pixels(after)));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps3SpriteCatalog.Context>)catalog.Contexts)[0] = catalog.Contexts[1]);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)catalog.Templates[0].BoundsBytes)[0] = 0);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps3SpriteCatalog.Piece>)catalog.Templates[0].Pieces).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(-1, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadStoredArt(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedArt(0, 1681));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadFramePointer(7, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadGroupPaletteSource(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetLayout(0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrameTransformed(0, 0, 0x80, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(0, 0));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(0, menuLevelIndex: 0));
        Assert.Throws<ArgumentException>(() => catalog.ReadPalette(2, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, 15, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, 0, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPlayerPaletteSource(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPlayerPaletteSource(0, -1));
        Assert.Throws<OperationCanceledException>(() => GbcThps3SpriteCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(0, 0, new CancellationToken(true)));
    }

    private static void AssertLayout(JsonElement expected, GbcThps3SpriteCatalog.Layout actual)
    {
        Assert.Equal(expected.GetProperty("flip").GetByte(), actual.Flip);
        Assert.Equal(expected.GetProperty("width").GetInt32(), actual.PixelWidth);
        Assert.Equal(expected.GetProperty("height").GetInt32(), actual.PixelHeight);
        Assert.Equal(expected.GetProperty("minimumOamOffsetX").GetInt32(), actual.MinimumOamOffsetX);
        Assert.Equal(expected.GetProperty("minimumOamOffsetY").GetInt32(), actual.MinimumOamOffsetY);
        Assert.Equal(expected.GetProperty("pixelOriginOffsetX").GetInt32(), actual.PixelOriginOffsetX);
        Assert.Equal(expected.GetProperty("pixelOriginOffsetY").GetInt32(), actual.PixelOriginOffsetY);
        Assert.Equal(expected.GetProperty("objectAnchorX").GetInt32(), actual.ObjectAnchorX);
        Assert.Equal(expected.GetProperty("objectAnchorY").GetInt32(), actual.ObjectAnchorY);
    }

    private static void AssertSource(JsonElement expected, GbcThps3SpriteCatalog.Source actual, byte[] bytes)
    {
        Assert.Equal(expected.GetProperty("bank").GetByte(), actual.Bank);
        Assert.Equal(expected.GetProperty("address").GetUInt16(), actual.Address);
        Assert.Equal(expected.GetProperty("romOffset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Bytes, bytes.Length);
        Assert.Equal(actual.Sha256, Hash(bytes));
    }

    private static void AssertDigest(JsonElement expected, byte[] bytes)
    {
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), bytes.Length);
        Assert.Equal(expected.GetProperty("sha256").GetString(), Hash(bytes));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden(string name)
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "GBC goldens unavailable");
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, name)));
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}