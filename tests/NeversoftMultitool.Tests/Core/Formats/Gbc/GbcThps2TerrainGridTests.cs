using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2TerrainGridTests(TestPaths paths)
{
    [Fact]
    public void AllThreeSourceRootsAnd48ColumnsRetainExactCartridgeBytes()
    {
        var rom = Rom();
        var catalog = GbcThps2TerrainGrid.Load(rom);
        using var golden = Golden();
        Assert.Equal([1, 3, 5], catalog.Levels.Select(value => value.GlobalLevel));
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Selector];
            Check(expected.GetProperty("selection"), level.Selection);
            Check(expected.GetProperty("root"), level.Root);
            Check(expected.GetProperty("columnsSource"), level.ColumnTable);
            Assert.Equal(16, level.Columns.Count);
            foreach (var column in level.Columns)
            {
                var reference = expected.GetProperty("columns")[column.Index];
                Check(reference.GetProperty("pointer"), column.Pointer);
                Check(reference.GetProperty("source"), column.Data);
            }
        }

        Check(golden.RootElement.GetProperty("initializer"), catalog.Initializer);
        Check(golden.RootElement.GetProperty("consumer"), catalog.Consumer);
        Check(golden.RootElement.GetProperty("groupGate"), catalog.GroupGate);
        Check(golden.RootElement.GetProperty("controllerSamples"), catalog.ControllerSamples);
        Assert.Equal(rom.AsSpan(0x12C2, 11).ToArray(), catalog.ReadSource(catalog.Mapper));
        return;

        void Check(JsonElement expected, GbcThps2TerrainGrid.Source source)
        {
            Assert.Equal(expected.GetProperty("bank").GetInt32(), source.Bank);
            Assert.Equal(expected.GetProperty("address").GetUInt16(), source.Address);
            Assert.Equal(expected.GetProperty("romOffset").GetInt32(), source.RomOffset);
            Assert.Equal(Bytes(expected, "sourceHex"), catalog.ReadSource(source));
            Assert.Equal(expected.GetProperty("sha256").GetString(), source.Sha256);
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
    }

    [Fact]
    public void EveryGridCellMatches49152OriginalInstructionQueries()
    {
        var catalog = GbcThps2TerrainGrid.Load(Rom());
        using var golden = Golden();
        Assert.Equal(49536, golden.RootElement.GetProperty("sourceQueryCalls").GetInt32());
        Assert.Equal(3665664, golden.RootElement.GetProperty("sourceInstructions").GetInt32());
        var calls = 0;
        foreach (var level in golden.RootElement.GetProperty("levels").EnumerateArray())
        {
            var reference = Bytes(level, "originalQueryWordsHex");
            var actual = new byte[reference.Length];
            var offset = 0;
            for (ushort y = 0; y < 256; y += 8)
            {
                for (ushort x = 0; x < 4096; x += 8)
                {
                    var sample = catalog.Query(level.GetProperty("globalLevel").GetInt32(), x, y,
                        TestContext.Current.CancellationToken);
                    BinaryPrimitives.WriteUInt16LittleEndian(actual.AsSpan(offset, 2), sample.Word);
                    offset += 2;
                    calls++;
                }
            }

            Assert.Equal(reference, actual);
            Assert.Equal(level.GetProperty("originalQueryWordsSha256").GetString(), Hash(actual));
        }

        Assert.Equal(49152, calls);
    }

    [Fact]
    public void All384ByteWrappingAndBankCasesMatchNativeProjectionAndOrderedWrites()
    {
        var catalog = GbcThps2TerrainGrid.Load(Rom());
        using var golden = Golden();
        var calls = 0;
        foreach (var row in golden.RootElement.GetProperty("edgeCases").EnumerateArray())
        {
            var level = catalog.Levels.Single(value => value.GlobalLevel == row.GetProperty("globalLevel").GetInt32());
            var state = new byte[11];
            BinaryPrimitives.WriteUInt16LittleEndian(state, row.GetProperty("vertical").GetUInt16());
            BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(2), row.GetProperty("horizontal").GetUInt16());
            state[4] = row.GetProperty("inputBankShadow").GetByte();
            catalog.ReadSource(level.Root).CopyTo(state, 5);
            state[8] = 0xA5;
            state[9] = 0x5A;
            state[10] = 0x7D;
            var unchanged = (byte[])state.Clone();
            var result = catalog.QueryNative(state, row.GetProperty("inputRomBank").GetByte(),
                TestContext.Current.CancellationToken);
            var reference = row.GetProperty("result");
            var expected = (byte[])state.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(8), reference.GetProperty("word").GetUInt16());
            expected[10] = reference.GetProperty("scratch").GetByte();
            Assert.Equal(unchanged, state);
            Assert.Equal(expected, result.State.NativeControl);
            Assert.Equal(reference.GetProperty("romBank").GetByte(), result.State.RomBank);
            Assert.Equal(reference.GetProperty("word").GetUInt16(), result.Sample.Word);
            Assert.Equal(reference.GetProperty("address").GetUInt16(), result.Sample.SourceAddress);
            Assert.Equal(reference.GetProperty("byteOffset").GetInt32(), result.Sample.ByteOffset);
            Assert.Equal(reference.GetProperty("writes").EnumerateArray().Select(value =>
                    new GbcThps2TerrainGrid.NativeWrite(value[0].GetUInt16(), value[1].GetUInt16(), value[2].GetByte())),
                result.OrderedWrites);
            calls++;
        }

        Assert.Equal(384, calls);
    }

    [Fact]
    public void All720CapturedQueriesAfterSourceStageSelectionMatchNativeControlAndWrites()
    {
        var catalog = GbcThps2TerrainGrid.Load(Rom());
        using var golden = Golden();
        Assert.Equal(720, golden.RootElement.GetProperty("nativeCallBoundaries").GetInt32());
        Assert.Equal(52560, golden.RootElement.GetProperty("nativeInstructions").GetInt32());
        var calls = 0;
        foreach (var row in golden.RootElement.GetProperty("nativeCases").EnumerateArray())
        {
            var result = catalog.QueryNative(Bytes(row, "beforeControlHex"), row.GetProperty("beforeRomBank").GetByte(),
                TestContext.Current.CancellationToken);
            Assert.Equal(Bytes(row, "afterControlHex"), result.State.NativeControl);
            Assert.Equal(row.GetProperty("afterRomBank").GetByte(), result.State.RomBank);
            Assert.Equal(row.GetProperty("orderedWrites").EnumerateArray().Select(value =>
                    new GbcThps2TerrainGrid.NativeWrite(value[0].GetUInt16(), value[1].GetUInt16(), value[2].GetByte())),
                result.OrderedWrites);
            calls++;
        }

        Assert.Equal(720, calls);
    }

    [Fact]
    public void UnknownRootsAndColumnsRejectAndOwnedSnapshotsRemainImmutable()
    {
        var rom = Rom();
        var catalog = GbcThps2TerrainGrid.Load(rom);
        var source = catalog.Levels[0].Columns[0].Data;
        var copy = catalog.ReadSource(source);
        copy[0] ^= 1;
        Assert.NotEqual(copy, catalog.ReadSource(source));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(source with { Address = (ushort)(source.Address + 2) }));
        foreach (var level in new[] { -1, 0, 2, 4, 6, 7 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Query(level, 0, 0));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Query(1, 4096, 0));
        Assert.Throws<OperationCanceledException>(() => catalog.Query(1, 0, 0, new(true)));
        Assert.Throws<ArgumentException>(() => catalog.QueryNative(new byte[10], 5));
        var state = new byte[11];
        state[4] = 5;
        Assert.Throws<InvalidDataException>(() => catalog.QueryNative(state, 71));
        catalog.ReadSource(catalog.Levels[0].Root).CopyTo(state, 5);
        var result = catalog.QueryNative(state, 71);
        var before = result.State.CopyNativeControl();
        Array.Fill(state, (byte)0xFF);
        var snapshotCopy = result.State.CopyNativeControl();
        Array.Fill(snapshotCopy, (byte)0);
        Assert.Equal(before, result.State.NativeControl);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(before, 128));
        Assert.Throws<OperationCanceledException>(() => catalog.QueryNative(before, 5, new(true)));
        rom[source.RomOffset] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps2TerrainGrid.Load(rom));
        Assert.Throws<OperationCanceledException>(() => GbcThps2TerrainGrid.Load(rom, new(true)));
        Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(
        Path.Combine(paths.GoldenFilesDir!, "GbcThps2TerrainGrid.json")));
    private static byte[] Bytes(JsonElement value, string property) => Convert.FromHexString(value.GetProperty(property).GetString()!);
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
