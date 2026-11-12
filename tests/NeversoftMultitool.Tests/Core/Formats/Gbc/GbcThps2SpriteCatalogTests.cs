using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2SpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void All5275SourceBoundBodyRastersAndAnchorsMatchIndependentGolden()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(52, catalog.Contexts.Count);
        var count = 0;
        foreach (var context in catalog.Contexts)
        {
            var source = golden.RootElement.GetProperty("contexts")[context.Index];
            var expected = golden.RootElement.GetProperty("bodyFrames")[context.Index];
            Assert.Equal(source.GetProperty("character").GetInt32(), context.CharacterIndex);
            Assert.Equal(source.GetProperty("mode").GetInt32(), context.ArtMode);
            Assert.Equal(source.GetProperty("spriteKind").GetInt32(), context.SpriteKind);
            Assert.Equal(source.GetProperty("records").GetInt32(), context.FrameCount);
            Assert.Equal(source.GetProperty("tableAddress").GetInt32(), context.ArtTable.Address);
            AssertSource(source.GetProperty("pointer"), context.ArtRootPointer,
                catalog.ReadSource(context.ArtRootPointer));
            foreach (var frame in context.Frames)
            {
                var reference = expected.GetProperty("frames")[frame.Index];
                Assert.Equal(reference.GetProperty("pieceAddress").GetInt32(), frame.PieceFrameAddress);
                Assert.Equal(reference.GetProperty("artDescriptorOffset").GetInt32(), frame.Art.Descriptor.RomOffset);
                Assert.Equal(reference.GetProperty("minimumOamOffsetX").GetInt32(), frame.MinimumOamOffsetX);
                Assert.Equal(reference.GetProperty("minimumOamOffsetY").GetInt32(), frame.MinimumOamOffsetY);
                Assert.Equal(reference.GetProperty("pixelAnchorOffsetX").GetInt32(), frame.PixelOriginOffsetX);
                Assert.Equal(reference.GetProperty("pixelAnchorOffsetY").GetInt32(), frame.PixelOriginOffsetY);
                Assert.Equal(-frame.PixelOriginOffsetX, frame.ObjectAnchorX);
                Assert.Equal(-frame.PixelOriginOffsetY, frame.ObjectAnchorY);
                Assert.Equal(32, frame.PixelWidth);
                Assert.Equal(32, frame.PixelHeight);
                using var image = GbcRasterOracle.Image(catalog.RenderFrame(context.Index, frame.Index, token: TestContext.Current.CancellationToken));
                Assert.Equal(reference.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
                count++;
            }
        }

        Assert.Equal(5275, count);
    }

    [Fact]
    public void All3169ArtRecordsPreserveIndependentRawAndCompressedSourceExtents()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(34, catalog.ArtTables.Count);
        var rawCount = 0;
        var compressedCount = 0;
        foreach (var table in catalog.ArtTables)
        {
            var expected = golden.RootElement.GetProperty("artTables")[table.Index];
            Assert.Equal(expected.GetProperty("address").GetInt32(), table.Address);
            Assert.Equal(expected.GetProperty("records").GetArrayLength(), table.Records.Count);
            var context = catalog.Contexts.First(value => value.ArtTable.Address == table.Address);
            foreach (var record in table.Records)
            {
                var source = expected.GetProperty("records")[record.Index];
                AssertSource(source.GetProperty("descriptor"), record.Descriptor,
                    catalog.ReadArtDescriptor(context.Index, record.Index));
                Assert.Equal(source.GetProperty("descriptorHex").GetString(), record.DescriptorHex);
                Assert.Equal(source.GetProperty("bank").GetInt32(), record.Bank);
                Assert.Equal(source.GetProperty("address").GetInt32(), record.Address);
                Assert.Equal(source.GetProperty("uploadedSha256").GetString(), record.DecodedSha256);
                var decoded = catalog.ReadDecodedArt(context.Index, record.Index);
                Assert.Equal(512, decoded.Length);
                Assert.Equal(record.DecodedSha256, Hash(decoded));
                Assert.Equal(0, record.VramBank);
                Assert.Equal(0x8000, record.VramAddress);
                if (record.IsCompressed)
                {
                    var compression = source.GetProperty("compression");
                    Assert.NotNull(record.CompressedHeader);
                    AssertSource(compression.GetProperty("header"), record.CompressedHeader,
                        catalog.ReadCompressedHeader(context.Index, record.Index));
                    AssertSource(compression.GetProperty("tokenSource"), record.StoredSource,
                        catalog.ReadStoredArt(context.Index, record.Index));
                    Assert.Equal(compression.GetProperty("relativeOffset").GetInt32(), record.RelativeTokenOffset);
                    Assert.Equal(compression.GetProperty("declaredStoredBytes").GetInt32(), record.DeclaredStoredBytes);
                    Assert.Equal(compression.GetProperty("bootZeroSeedReadCount").GetInt32(),
                        record.BootZeroSeedReadCount);
                    Assert.True(record.BootZeroSeedReadCount > 0);
                    Assert.Equal(record.CompressedHeader.RomOffset + record.RelativeTokenOffset,
                        record.StoredSource.RomOffset);
                    Assert.Equal(record.DeclaredStoredBytes, record.StoredSource.Bytes);
                    compressedCount++;
                }
                else
                {
                    Assert.Null(record.CompressedHeader);
                    Assert.Equal(32, record.TileCount);
                    AssertSource(source.GetProperty("source"), record.StoredSource,
                        catalog.ReadStoredArt(context.Index, record.Index));
                    Assert.Equal(catalog.ReadStoredArt(context.Index, record.Index), decoded);
                    rawCount++;
                }
            }
        }

        Assert.Equal(1476, rawCount);
        Assert.Equal(1693, compressedCount);
    }

    [Fact]
    public void AllTemplatesRemainAvailableWhileRuntimeAndUnboundReferencesStayMetadataOnly()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var pieces = golden.RootElement.GetProperty("pieceCensus");
        Assert.Equal(18, catalog.TemplateTables.Count);
        Assert.Equal(132, catalog.Templates.Count);
        var pointers = 0;
        foreach (var table in catalog.TemplateTables)
        {
            var expected = pieces.GetProperty("tables")[table.Kind];
            AssertSource(expected.GetProperty("rootPointer"), table.RootPointer, catalog.ReadSource(table.RootPointer));
            AssertSource(expected.GetProperty("table"), table.Source, catalog.ReadSource(table.Source));
            Assert.Equal(expected.GetProperty("records").GetArrayLength(), table.References.Count);
            foreach (var reference in table.References)
            {
                var source = expected.GetProperty("records")[reference.Index];
                AssertSource(source.GetProperty("pointer"), reference.Pointer, catalog.ReadSource(reference.Pointer));
                Assert.Equal(source.GetProperty("address").GetInt32(), reference.Address);
                pointers++;
            }
        }

        Assert.Equal(1187, pointers);
        foreach (var template in catalog.Templates)
        {
            var expected = pieces.GetProperty("frames").EnumerateArray()
                .Single(frame => frame.GetProperty("address").GetInt32() == template.Address);
            AssertSource(expected, template.Source, catalog.ReadSource(template.Source));
            Assert.Equal(expected.GetProperty("pieceCount").GetInt32(), template.PieceCount);
            for (var index = 0; index < template.Pieces.Count; index++)
            {
                var source = expected.GetProperty("pieces")[index];
                var piece = template.Pieces[index];
                Assert.Equal(unchecked((sbyte)source[0].GetByte()), piece.Y);
                Assert.Equal(unchecked((sbyte)source[1].GetByte()), piece.X);
                Assert.Equal(source[2].GetByte(), piece.Tile);
                Assert.Equal(source[3].GetByte(), piece.XorFlags);
                Assert.Equal(source[4].GetByte(), piece.OrFlags);
            }
        }

        var runtime = catalog.TemplateTables[0].References[12];
        Assert.Equal(0xC402, runtime.Address);
        Assert.Null(runtime.Template);
        Assert.Equal(57, catalog.TemplateTables[8].References.Count);
        Assert.NotNull(catalog.TemplateTables[8].References[56].Template);
        Assert.Equal(56, catalog.Contexts[15].FrameCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(15, 56, token: TestContext.Current.CancellationToken));
        Assert.All(catalog.Contexts, context => Assert.InRange(context.SpriteKind, 2, 17));
        foreach (var table in catalog.SourceTables)
        {
            Assert.Equal(table.RecordBytes * table.RecordCount, table.Source.Bytes);
            Assert.Equal(table.Source.Sha256, Hash(catalog.ReadSource(table.Source)));
        }

        foreach (var evidence in catalog.Evidence)
        {
            Assert.Equal(evidence.Source.Sha256, Hash(catalog.ReadSource(evidence.Source)));
        }
    }

    [Fact]
    public void ThreeClothingChoicesMatchIndependentPalettesAndAlternateRasters()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(39, catalog.Palettes.Count);
        foreach (var palette in catalog.Palettes)
        {
            var expected =
                golden.RootElement.GetProperty("palettes").GetProperty("variants")[
                    palette.CharacterIndex * 3 + palette.ClothingIndex];
            var bytes = catalog.ReadPalette(palette.CharacterIndex, palette.ClothingIndex);
            Assert.Equal(expected.GetProperty("bytesHex").GetString(), Convert.ToHexStringLower(bytes));
            Assert.Equal(expected.GetProperty("sha256").GetString(), palette.Sha256);
            Assert.Equal(palette.Sha256, Hash(bytes));
            AssertSource(expected.GetProperty("skin"), palette.Skin, catalog.ReadSource(palette.Skin));
            AssertSource(expected.GetProperty("shared"), palette.Shared, catalog.ReadSource(palette.Shared));
            AssertSource(expected.GetProperty("clothingWord"), palette.ClothingWord,
                catalog.ReadSource(palette.ClothingWord));
        }

        Assert.Equal(13, catalog.UnboundPaletteWords.Count);
        foreach (var word in catalog.UnboundPaletteWords)
        {
            var expected =
                golden.RootElement.GetProperty("palettes").GetProperty("unboundFourthWords")[word.CharacterIndex];
            AssertSource(expected, word.Source, catalog.ReadSource(word.Source));
            Assert.Equal(0x7EBF, word.Value);
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(word.CharacterIndex, 3));
        }

        var alternates = golden.RootElement.GetProperty("alternateClothingFrames");
        Assert.Equal(104, alternates.GetArrayLength());
        foreach (var frame in alternates.EnumerateArray())
        {
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(frame.GetProperty("contextIndex").GetInt32(), frame.GetProperty("frameIndex").GetInt32(), frame.GetProperty("clothingIndex").GetInt32(), TestContext.Current.CancellationToken));
            Assert.Equal(frame.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
        }
    }

    [Fact]
    public void AnimationMetadataRetainsExactSourceGraphWithoutInventingPlayback()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var scripts = golden.RootElement.GetProperty("scripts");
        Assert.Equal(248, catalog.ScriptRoots.Count);
        Assert.Equal(9, catalog.ScriptRoots.Count(root => root.IsNull));
        Assert.Equal(217,
            catalog.ScriptRoots.Where(root => !root.IsNull).Select(root => root.Address).Distinct().Count());
        foreach (var root in catalog.ScriptRoots)
        {
            Assert.Equal(scripts.GetProperty("roots")[root.Index].GetProperty("address").GetInt32(), root.Address);
            Assert.Equal(root.Pointer.Sha256, Hash(catalog.ReadSource(root.Pointer)));
        }

        Assert.Equal(2191, catalog.ScriptCommands.Count);
        var edges = scripts.GetProperty("staticEdges").EnumerateArray()
            .ToLookup(edge => edge.GetProperty("source").GetInt32(), edge => edge.GetProperty("target").GetInt32());
        for (var index = 0; index < catalog.ScriptCommands.Count; index++)
        {
            var command = catalog.ScriptCommands[index];
            var expected = scripts.GetProperty("commands")[index];
            Assert.Equal(expected.GetProperty("address").GetInt32(), command.Address);
            Assert.Equal(expected.GetProperty("opcode").GetByte(), command.Opcode);
            Assert.Equal(expected.GetProperty("name").GetString(), command.Name);
            AssertSource(expected, command.Source, catalog.ReadSource(command.Source));
            Assert.Equal(expected.GetProperty("hex").GetString(),
                Convert.ToHexStringLower(catalog.ReadSource(command.Source)));
            Assert.Equal(edges[command.Address].Order(), command.StaticTargets.Select(target => (int)target).Order());
        }

        Assert.Equal(37, catalog.CommandHandlers.Count);
        Assert.Equal(12, catalog.CommandHandlers.Count(handler => handler.ObservedInSourceScripts));
        foreach (var handler in catalog.CommandHandlers)
        {
            var expected = scripts.GetProperty("dispatch")[handler.Opcode / 2];
            Assert.Equal(expected.GetProperty("name").GetString(), handler.Name);
            Assert.Equal(expected.GetProperty("handler").GetInt32(), handler.HandlerAddress);
            var operands = expected.GetProperty("operandBytes");
            Assert.Equal(operands.ValueKind == JsonValueKind.Null ? null : operands.GetInt32(), handler.OperandBytes);
            Assert.Equal(handler.Pointer.Sha256, Hash(catalog.ReadSource(handler.Pointer)));
        }

        Assert.False(catalog.CommandHandlers[2]
            .ObservedInSourceScripts); // Call exists but is not used by the source union.
        Assert.Null(catalog.CommandHandlers[31].OperandBytes);
    }

    [Fact]
    public void NaturalOpaqueSpritePixelsAndControlledCompressedArtMatchNativeCaptures()
    {
        var catalog = GbcThps2SpriteCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var total = 0;
        foreach (var capture in golden.RootElement.GetProperty("nativeFrames").EnumerateArray())
        {
            var context = capture.GetProperty("contextIndex").GetInt32();
            var frame = capture.GetProperty("frameIndex").GetInt32();
            Assert.Equal(capture.GetProperty("nativeArtSha256").GetString(),
                Hash(catalog.ReadDecodedArt(context, frame)));
            Assert.Equal(capture.GetProperty("nativePaletteSha256").GetString(),
                Hash(catalog.ReadPalette(catalog.Contexts[context].CharacterIndex)));
            using var image = GbcRasterOracle.Image(catalog.RenderFrame(context, frame, token: TestContext.Current.CancellationToken));
            using var opaque = new MemoryStream();
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var color = image[x, y];
                    if (color.A == 0)
                    {
                        continue;
                    }

                    opaque.WriteByte(color.R);
                    opaque.WriteByte(color.G);
                    opaque.WriteByte(color.B);
                    opaque.WriteByte(color.A);
                }
            }

            Assert.Equal(capture.GetProperty("opaquePixelCount").GetInt32(), opaque.Length / 4);
            Assert.Equal(capture.GetProperty("nativeOpaqueCanvasOrderRgbaSha256").GetString(), Hash(opaque.ToArray()));
            total += (int)opaque.Length / 4;
        }

        Assert.Equal(1337, total);
        var compressed = catalog.ReadDecodedArt(1, 0);
        foreach (var capture in golden.RootElement.GetProperty("compressedNativeComparison").GetProperty("frames")
                     .EnumerateArray())
        {
            Assert.Equal(capture.GetProperty("nativeVramSha256").GetString(), Hash(compressed));
            Assert.Equal(capture.GetProperty("nativeWram2Sha256").GetString(), Hash(compressed));
            Assert.Equal(new string('0', 36), capture.GetProperty("zeroHistorySeedHex").GetString());
        }
    }

    [Fact]
    public void IdentitySnapshotBoundsAndRegisteredSourceMembershipAreEnforced()
    {
        Assert.False(GbcThps2SpriteCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps2SpriteCatalog.Load([], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps2SpriteCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.RenderFrame(1, 0, token: TestContext.Current.CancellationToken));
        var hash = Hash(Pixels(before));
        var unregistered = new GbcThps2SpriteCatalog.Source(0, 0x100, 0x100, 4, Hash(rom.AsSpan(0x100, 4).ToArray()));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(unregistered));
        Assert.Throws<ArgumentException>(() =>
            catalog.ReadSource(catalog.Contexts[0].ArtRootPointer with { Sha256 = "incorrect" }));
        Array.Fill(rom, (byte)0);
        Assert.False(GbcThps2SpriteCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps2SpriteCatalog.Load(rom, TestContext.Current.CancellationToken));
        byte[][] copies =
        [
            catalog.ReadArtDescriptor(1, 0), catalog.ReadStoredArt(1, 0),
            catalog.ReadCompressedHeader(1, 0), catalog.ReadDecodedArt(1, 0),
            catalog.ReadPieceFrame(1, 0), catalog.ReadPalette(0)
        ];
        foreach (var copy in copies)
        {
            Array.Fill(copy, (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.RenderFrame(1, 0, token: TestContext.Current.CancellationToken));
        Assert.Equal(hash, Hash(Pixels(after)));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(-1, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(52, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedArt(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedArt(0, 124));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(13));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(0, 0, 3, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidOperationException>(() => catalog.ReadCompressedHeader(0, 0));
        Assert.Throws<OperationCanceledException>(() => GbcThps2SpriteCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(0, 0, token: new CancellationToken(true)));
    }

    private static void AssertSource(JsonElement expected, GbcThps2SpriteCatalog.Source actual, byte[] bytes)
    {
        Assert.Equal(expected.GetProperty("offset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Bytes, bytes.Length);
        Assert.Equal(actual.Sha256, Hash(bytes));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden()
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "GBC goldens unavailable");
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "GbcThps2Sprites.json")));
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