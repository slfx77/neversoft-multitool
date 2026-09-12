using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Lookup = NeversoftMultitool.Core.Formats.Gbc.GbcThps1TerrainLookup;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1TerrainLookupTests(TestPaths paths)
{
    [Fact]
    public void AllFiveTablesAnd2560WordsRetainExactSourceOwnershipAndOverrideSemantics()
    {
        var rom = Rom();
        var catalog = GbcThps1TerrainCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        Assert.Equal(5, catalog.Tables.Count);
        Assert.Equal(rom.AsSpan(0x1D43C, 10).ToArray(), catalog.ReadSource(catalog.RootTable));
        Assert.Equal(rom.AsSpan(0x3215, 0x32B7 - 0x3215).ToArray(), catalog.ReadSource(catalog.RingConsumer));
        Assert.Equal(rom.AsSpan(0x32B7, 0x33BE - 0x32B7).ToArray(), catalog.ReadSource(catalog.WorldConsumer));
        foreach (var table in catalog.Tables)
        {
            var expected = golden.RootElement.GetProperty("tables")[table.LevelIndex];
            var raw = Bytes(expected.GetProperty("records"), "sourceHex");
            Assert.Equal(raw, catalog.ReadSource(table.Source));
            Assert.Equal(S(expected.GetProperty("records"), "sha256"), table.Source.Sha256);
            Assert.Equal(512, table.Records.Count);
            for (var index = 0; index < 512; index++)
            {
                var record = table.Records[index];
                var word = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(index * 2));
                Assert.Equal(word, record.RawWord);
                Assert.Equal(raw.AsSpan(index * 2, 2).ToArray(), catalog.ReadSource(record.Source));
                Assert.Equal(table.Source.RomOffset + index * 2, record.Source.RomOffset);
                var attribute = (byte)(index < 256 ? 0xF7 : 0xFF);
                Assert.Equal(word, catalog.Classify(table.LevelIndex, (byte)index, attribute).EffectiveWord);
                Assert.Equal((byte)word, catalog.Classify(table.LevelIndex, (byte)index, attribute, 255).EffectiveWord);
            }
        }

        var copy = catalog.ReadSource(catalog.RootTable);
        Array.Fill(copy, (byte)0);
        Assert.Equal(0x46, catalog.ReadSource(catalog.RootTable)[0]);
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.RootTable with { Address = 0x543D }));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Classify(5, 0, 0));
        rom[0x1D43C] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps1TerrainCatalog.Load(rom));
        Assert.Equal(0x46, catalog.ReadSource(catalog.RootTable)[0]);
        Assert.Throws<OperationCanceledException>(() => GbcThps1TerrainCatalog.Load(rom, new(true)));
    }

    [Fact]
    public void All7519OriginalCallsMatchSharedBytesBanksOrderedWritesAndSourceReads()
    {
        var catalog = GbcThps1TerrainCatalog.Load(Rom());
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(GbcThps1TerrainCatalog.SupportedSha256, S(root, "romSha256"));
        Assert.Equal(0, I(root, "nativeCallBoundaries"));
        Assert.Equal(773625, I(root, "originalInstructions"));
        Assert.Equal(root.GetProperty("globals").EnumerateArray().Select(value => value.GetUInt16()), Lookup.NativeAddresses);
        var rings = root.GetProperty("ringSeeds").EnumerateArray().Select(value => Convert.FromHexString(value.GetString()!)).ToArray();
        var count = 0;
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var control = Bytes(row, "beforeHex");
            var ring = (byte[])rings[I(row, "ringSeed")].Clone();
            foreach (var patch in row.GetProperty("ringPatches").EnumerateArray()) ring[patch[0].GetInt32()] = patch[1].GetByte();
            var originalRing = (byte[])ring.Clone();
            var result = Run(catalog, row, control, ring);
            Assert.Equal(Bytes(row, "afterHex"), result.State.CopyNativeControl());
            Assert.Equal(Bytes(row, "beforeHex"), control);
            Assert.Equal(originalRing, ring);
            var expected = row.GetProperty("lookup");
            Assert.Equal(S(expected, "outcome") switch
            {
                "classified" => Lookup.QueryOutcome.Classified,
                "ringRightBorder" => Lookup.QueryOutcome.RingRightBorder,
                "worldHorizontalBorder" => Lookup.QueryOutcome.WorldHorizontalBorder,
                _ => throw new InvalidDataException()
            }, result.Outcome);
            if (expected.TryGetProperty("mapX", out var x)) Assert.Equal(x.GetUInt16(), result.MapX);
            if (expected.TryGetProperty("mapY", out var y)) Assert.Equal(y.GetUInt16(), result.MapY);
            if (expected.TryGetProperty("ringOffset", out var ringOffset)) Assert.Equal(ringOffset.GetInt32(), result.RingOffset);
            if (result.Classification is { } classified)
            {
                Assert.Equal(I(expected, "rawWord"), classified.Record.RawWord);
                Assert.Equal(I(expected, "resultWord"), classified.EffectiveWord);
                Assert.Equal(I(expected, "classAddress"), classified.Record.Source.Address);
            }
            else Assert.NotEqual(Lookup.QueryOutcome.Classified, result.Outcome);

            if (result.World is { } world)
            {
                Assert.Equal(I(expected, "gridIndex"), world.GridIndex);
                Assert.Equal(I(expected, "chunkId"), world.ChunkIndex);
                Assert.Equal(I(expected, "chunkCell"), world.ChunkCell);
                Assert.Equal(I(expected, "metatile"), world.MetatileIndex);
                Assert.Equal(I(expected, "pairAddress"), world.PairAddress);
            }

            var writes = Bytes(row, "writesHex");
            Assert.Equal(writes.Length / 5, result.NativeWrites.Count);
            foreach (var (write, index) in result.NativeWrites.Select((value, index) => (value, index)))
            {
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(writes.AsSpan(index * 5)), write.InstructionAddress);
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(writes.AsSpan(index * 5 + 2)), write.Address);
                Assert.Equal(writes[index * 5 + 4], write.Value);
            }

            var reads = Bytes(row, "readsHex");
            Assert.Equal(reads.Length / 6, result.Reads.Count);
            foreach (var (read, index) in result.Reads.Select((value, index) => (value, index)))
            {
                var at = index * 6;
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(reads.AsSpan(at)), read.InstructionAddress);
                Assert.Equal(reads[at + 2] == 255 ? null : (byte?)reads[at + 2], read.RomBank);
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(reads.AsSpan(at + 3)), read.Address);
                Assert.Equal(reads[at + 5], read.Value);
                if (read.Owner is { } owner)
                {
                    Assert.Equal(Lookup.ReadStorage.Rom, read.Storage);
                    Assert.Equal(owner.Address + read.OwnerOffset!.Value, read.Address);
                    Assert.Equal(catalog.ReadSource(owner)[read.OwnerOffset.Value], read.Value);
                }
                else Assert.Equal(Lookup.ReadStorage.MappedWram, read.Storage);
            }
            count++;
        }
        Assert.Equal(7519, count);
    }

    [Fact]
    public void BordersBypassClassifierAndWorldRejectsUnownedVerticalOrLiveBindings()
    {
        var catalog = GbcThps1TerrainCatalog.Load(Rom());
        using var golden = Golden();
        var cases = golden.RootElement.GetProperty("cases");
        var ringBorder = cases.EnumerateArray().First(row => S(row.GetProperty("lookup"), "outcome") == "ringRightBorder");
        var ring = new byte[2048];
        var control = Bytes(ringBorder, "beforeHex");
        control[22] = 255; // Invalid class selector is never read on the original border path.
        control[17] = 1;
        control[2] = 255;
        var result = Run(catalog, ringBorder, control, ring);
        Assert.Equal(0x1000, result.State.ResultWord);
        Assert.Empty(result.Reads);
        Assert.Equal(control.AsSpan(25, 6).ToArray(), result.State.CopyNativeControl().AsSpan(25, 6).ToArray());
        Assert.Equal(2, result.NativeWrites.Count);
        var worldBorder = cases.EnumerateArray().First(row => S(row.GetProperty("lookup"), "outcome") == "worldHorizontalBorder");
        control = Bytes(worldBorder, "beforeHex");
        control[22] = 255;
        control[17] = 1;
        control[2] = 255;
        result = Run(catalog, worldBorder, control, ring);
        Assert.Equal(0x1000, result.State.ResultWord);
        Assert.Empty(result.Reads);
        Assert.Equal(4, result.NativeWrites.Count);
        Assert.Equal(control[30], result.State.RomBank);

        var world = cases.EnumerateArray().First(row => S(row, "name") == "world-0-0-0-0-0");
        control = Bytes(world, "beforeHex");
        BinaryPrimitives.WriteUInt16LittleEndian(control.AsSpan(18, 2), (ushort)(catalog.Maps[0].PixelHeight + 24));
        var copy = (byte[])control.Clone();
        Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, control, 0));
        Assert.Equal(copy, control);
        foreach (var offset in new[] { 3, 4, 5, 7, 8, 10, 12, 13, 22 })
        {
            control = Bytes(world, "beforeHex");
            control[offset] ^= 128;
            var invalid = (byte[])control.Clone();
            Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, invalid, 0));
            Assert.Equal(control, invalid);
        }
    }

    [Fact]
    public void BoundsCancellationAndReturnedViewsPreserveInputAndSourceOwnership()
    {
        var catalog = GbcThps1TerrainCatalog.Load(Rom());
        using var golden = Golden();
        var row = golden.RootElement.GetProperty("cases").EnumerateArray().First(value => S(value, "name") == "world-0-0-0-0-0");
        var control = Bytes(row, "beforeHex");
        var result = Lookup.QueryWorld(catalog, control, 0);
        Assert.Equal(result.State.CopyNativeControl(), Lookup.QueryWorld(catalog, control, 0,
            new(result.Reads.Count, result.NativeWrites.Count)).State.CopyNativeControl());
        Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, control, 0, new(result.Reads.Count - 1)));
        Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, control, 0, new(MaxNativeWrites: result.NativeWrites.Count - 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lookup.QueryWorld(catalog, control, 0, new(MaxReads: 0)));
        Assert.Throws<OperationCanceledException>(() => Lookup.QueryWorld(catalog, control, 0, token: new(true)));
        Assert.Equal(Bytes(row, "beforeHex"), control);
        Assert.Throws<ArgumentException>(() => Lookup.QueryWorld(catalog, control.AsSpan(1).ToArray(), 0));
        Assert.Throws<ArgumentException>(() => Lookup.QueryRing(catalog, control, new byte[1023], new byte[1024], 0, 0));
        var invalidBank = (byte[])control.Clone();
        invalidBank[30] = 64;
        Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, invalidBank, 0));
        invalidBank[30] = 5;
        invalidBank[2] = 64;
        Assert.Throws<InvalidDataException>(() => Lookup.QueryWorld(catalog, invalidBank, 0));
        Assert.Equal(64, invalidBank[2]);
        var copy = result.State.CopyNativeControl();
        Array.Fill(copy, (byte)0);
        Assert.Equal(Bytes(row, "afterHex"), result.State.CopyNativeControl());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)result.State.NativeControl)[0] = 1);
        Assert.Throws<NotSupportedException>(() => ((IList<Lookup.NativeWrite>)result.NativeWrites).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => result.State.ReadNative(0xC800));
    }

    private static Lookup.QueryResult Run(GbcThps1TerrainCatalog catalog, JsonElement row, byte[] control, byte[] ring) =>
        I(row, "entry") == 0x3215
            ? Lookup.QueryRing(catalog, control, ring.AsSpan(0, 1024), ring.AsSpan(1024),
                row.GetProperty("inputB").GetByte(), row.GetProperty("inputC").GetByte(), token: TestContext.Current.CancellationToken)
            : Lookup.QueryWorld(catalog, control, row.GetProperty("inputA").GetByte(), token: TestContext.Current.CancellationToken);

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "Supported THPS1 GBC cartridge unavailable");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1TerrainLookup.json")));
    private static int I(JsonElement row, string property) => row.GetProperty(property).GetInt32();
    private static string S(JsonElement row, string property) => row.GetProperty(property).GetString()!;
    private static byte[] Bytes(JsonElement row, string property) => Convert.FromHexString(S(row, property));
}
