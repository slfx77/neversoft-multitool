using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps3MapCopyCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3MapCopyCatalogTests(TestPaths paths)
{
    [Fact]
    public void TwentyDescriptorsFifteenTriggerAliasesAndNineInitialMapProjectionsRetainOriginalOwners()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(S(root, "romSha256"), catalog.RomSha256);
        Assert.Equal(20, catalog.Descriptors.Count);
        Assert.Equal(53, catalog.GeneratedDescriptors.Count);
        Assert.Equal(15, catalog.Descriptors.Count(value => value.TriggerAlias is not null));
        Assert.Equal(catalog.Sources.Count,
            catalog.Sources.Select(value => (value.RomOffset, value.Bytes)).Distinct().Count());
        foreach (var source in catalog.Sources)
        {
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
            Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
            Assert.Equal(source.RomOffset + source.Bytes, source.RomEndExclusive);
        }

        foreach (var expected in root.GetProperty("sourceEvidence").EnumerateArray())
        {
            var source = catalog.Sources.Single(value => value.RomOffset == I(expected, "romOffset") &&
                value.Bytes == I(expected, "bytes"));
            CheckSource(catalog, source, expected);
        }

        foreach (var value in catalog.Descriptors)
        {
            var expected = root.GetProperty("descriptors")[value.Index];
            Assert.Equal(I(expected, "index"), value.Index);
            Assert.Equal(expected.GetProperty("levels")[0].GetInt32(), value.LevelIndex);
            Assert.Equal(S(expected, "rawHex"), value.RawHex);
            Assert.Equal(I(expected, "widthByte"), value.WidthByte);
            Assert.Equal(I(expected, "heightByte"), value.HeightByte);
            Assert.Equal(I(expected, "sourceX"), value.SourceX);
            Assert.Equal(I(expected, "sourceY"), value.SourceY);
            Assert.Equal(I(expected, "destinationX"), value.DestinationX);
            Assert.Equal(I(expected, "destinationY"), value.DestinationY);
            CheckSource(catalog, value.Source, expected.GetProperty("source"));
            var caller = expected.GetProperty("literalCallers")[0];
            Assert.Equal(I(caller, "taskEntry"), value.TaskBinding.Entry);
            Assert.Equal(S(caller, "taskKind"), value.TaskBinding.Kind);
            Assert.Equal(0x2C16 + value.LevelIndex * 3, value.TaskBinding.Pointer.Address);
            Assert.Equal(3, catalog.ReadSource(value.TaskBinding.Pointer)[0]);
            Assert.Equal(value.TaskBinding.Entry,
                BinaryPrimitives.ReadUInt16LittleEndian(catalog.ReadSource(value.TaskBinding.Pointer).AsSpan(1)));
            Assert.Equal(I(caller.GetProperty("selector"), "address"), value.Selector.Address);
            Assert.Equal(S(caller.GetProperty("selector"), "hex"), Hex(catalog.ReadSource(value.Selector)));
            if (value.TriggerAlias is not null)
            {
                var alias = expected.GetProperty("triggerAlias");
                CheckSource(catalog, value.TriggerAlias.Source, alias.GetProperty("source"));
                Assert.Equal(I(alias, "mask"), value.TriggerAlias.Mask);
                Assert.Equal(S(alias, "gate"), Hex(catalog.ReadSource(value.TriggerAlias.Gate)));
                Assert.Equal(10, value.TriggerAlias.DescriptorOffsetWithinRecord);
                Assert.Equal(value.Source.RomOffset, value.TriggerAlias.Source.RomOffset + 10);
                Assert.Equal(catalog.ReadSource(value.Source), catalog.ReadSource(value.TriggerAlias.Source)[10..]);
                Assert.Equal(I(alias, "conditionalCopyCall"), value.TriggerAlias.ConditionalCopyCall.Address);
                Assert.Equal(new byte[] { 0xCD, 0xDA, 0x34 }, catalog.ReadSource(value.TriggerAlias.ConditionalCopyCall));
            }
        }

        foreach (var state in root.GetProperty("states").EnumerateArray().Where(value =>
                     S(value, "kind") == "initialDecodedSourceMaps"))
        {
            var level = int.Parse(S(state, "id")[5..], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(S(state, "wramHex"), Hex(catalog.CreateInitialWram(level)));
        }

        Assert.Equal(120, root.GetProperty("triggerGateCases").GetArrayLength());
        Assert.Equal(0, I(root.GetProperty("retainedCaptureAudit"), "exactCopyBoundaryRows"));
        Assert.Equal(21, root.GetProperty("resultingAuthoredRasters").GetArrayLength());
    }

    [Fact]
    public void SixtyOriginalCopiesPreserveWholeWramOrderedActionsAndReturnRegistersIncludingOverlapAndWrapping()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        var states = root.GetProperty("states").EnumerateArray()
            .ToDictionary(value => S(value, "id"), value => Convert.FromHexString(S(value, "wramHex")));
        var count = 0;
        var cells = 0;
        foreach (var expected in root.GetProperty("cases").EnumerateArray())
        {
            var before = (byte[])states[S(expected, "stateId")].Clone();
            var raw = Convert.FromHexString(S(expected, "descriptorHex"));
            var address = expected.GetProperty("descriptorAddress").GetUInt16();
            Catalog.CopyResult result;
            if (address == 0xC9D2)
            {
                raw.CopyTo(before, 0x9D2);
                result = catalog.ApplyRawDescriptor(before, raw, address, I(expected, "initialWramBank"),
                    token: TestContext.Current.CancellationToken);
                Assert.Null(result.DescriptorSource);
            }
            else
            {
                var index = I(expected, "descriptorIndex");
                result = catalog.ApplyDescriptor(index, before, I(expected, "initialWramBank"),
                    token: TestContext.Current.CancellationToken);
                Assert.Equal(catalog.Descriptors[index].Source, result.DescriptorSource);
            }

            Assert.Equal(S(expected, "beforeWramSha256"), Hash(before));
            CheckResult(result, expected);
            Assert.Equal(address, result.DescriptorAddress);
            Assert.Equal(I(expected, "initialWramBank"), result.InitialWramBank);
            Assert.Equal(1, result.FinalWramBank);
            Assert.Equal(2, result.StackPointerDelta);
            Assert.Null(result.ProducerSource);
            if (S(expected, "name") == "overlapRight")
            {
                var after = result.ReadWram();
                Assert.NotEqual(before[0x2001], before[0x2000]);
                Assert.Equal(before[0x2000], after[0x2008]);
            }

            count++;
            cells += result.CellCount;
        }

        Assert.Equal(60, count);
        Assert.Equal(1305, cells);
    }

    [Fact]
    public void AllFiftyThreeGeneratedDescriptorsMatchOriginalProducerCopiesWithSeparatePreparation()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var producer = golden.RootElement.GetProperty("dynamicProducer");
        var wram = catalog.CreateInitialWram(2);
        var cells = 0;
        foreach (var expected in producer.GetProperty("calls").EnumerateArray())
        {
            var ordinal = I(expected, "ordinal");
            var descriptor = catalog.GeneratedDescriptors[ordinal];
            Assert.Equal(ordinal, descriptor.Ordinal);
            Assert.Equal(2, descriptor.LevelIndex);
            Assert.Equal(0xC9D2, descriptor.DescriptorAddress);
            Assert.Equal(S(expected, "descriptorHex"), descriptor.RawHex);
            Convert.FromHexString(descriptor.RawHex).CopyTo(wram, 0x9D2);
            Assert.Equal(S(expected, "beforeWramSha256"), Hash(wram));
            var snapshot = (byte[])wram.Clone();
            var result = catalog.ApplyGeneratedDescriptor(ordinal, wram, token: TestContext.Current.CancellationToken);
            Assert.Equal(snapshot, wram);
            Assert.Equal(descriptor.ProducerSource, result.ProducerSource);
            Assert.Null(result.DescriptorSource);
            CheckResult(result, expected);
            Assert.DoesNotContain(result.Actions, value => value.Address is >= 0xC000 and < 0xD000);
            wram = result.ReadWram();
            cells += result.CellCount;
        }

        Assert.Equal(848, cells);
        Assert.Equal(53, I(producer, "skippedSchedulerCalls"));
        Assert.Equal(0x4255, catalog.GeneratedProgram.SchedulerCall.Address);
        Assert.Equal(0x4258, catalog.GeneratedProgram.SchedulerResumeAddress);
        Assert.Equal(S(producer, "finalWramSha256"), Hash(wram));
    }

    [Fact]
    public void BoundsStaleDescriptorsCancellationAndDefensiveCopiesPreserveCallerState()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        var wram = catalog.CreateInitialWram(4);
        var input = (byte[])wram.Clone();
        var source = catalog.Descriptors[0].Source;
        var sourceBytes = catalog.ReadSource(source);
        Array.Fill(catalog.ReadSource(source), (byte)0xFF);
        Array.Clear(rom);
        Assert.Equal(sourceBytes, catalog.ReadSource(source));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(source with { Bytes = 11 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Source>)catalog.Sources).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Descriptor>)catalog.Descriptors).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.GeneratedDescriptor>)catalog.GeneratedDescriptors).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(-1, wram));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(20, wram));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyGeneratedDescriptor(53, wram));
        Assert.Throws<InvalidDataException>(() => catalog.ApplyGeneratedDescriptor(0, wram));
        Assert.Throws<ArgumentException>(() => catalog.ApplyDescriptor(1, new byte[32767]));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(1, wram, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(1, wram, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(1, wram, cellLimit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyDescriptor(1, wram, cellLimit: 65537));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.CreateInitialWram(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => Catalog.ReadVisualMap(wram, int.MaxValue, 1));
        Assert.Throws<ArgumentException>(() => Catalog.ReadCollisionMap(new byte[12], 1, 1));
        Assert.Equal(input, wram);

        byte[] raw = [2, 1, 0xF0, 7, 0xF0, 3, 0, 0, 0, 0];
        raw.CopyTo(wram, 0x9D2);
        input = (byte[])wram.Clone();
        Assert.Throws<InvalidDataException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xC9D2));
        Assert.Equal(input, wram); // First cell succeeds privately; second leaves map pages.
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xD000));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xCFF7));
        Assert.Throws<ArgumentException>(() => catalog.ApplyRawDescriptor(wram, raw[..9], 0xC9D2));
        raw[2] ^= 1;
        Assert.Throws<InvalidDataException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xC9D2));
        Array.Clear(raw);
        raw.CopyTo(wram, 0x9D2);
        Assert.Throws<InvalidDataException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xC9D2));
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.ApplyDescriptor(1, wram, token: cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.ApplyGeneratedDescriptor(0, wram, token: cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.ApplyRawDescriptor(wram, raw, 0xC9D2, token: cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.CreateInitialWram(4, cancelled));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(new byte[10]));
        var result = catalog.ApplyDescriptor(1, wram);
        var stable = result.ReadWram();
        Array.Fill(result.ReadWram(), (byte)0xFF);
        Assert.Equal(stable, result.ReadWram());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.MapAction>)result.Actions).Clear());
    }

    private static void CheckResult(Catalog.CopyResult result, JsonElement expected)
    {
        Assert.Equal(S(expected, "afterWramSha256"), Hash(result.ReadWram()));
        Assert.Equal(I(expected, "cellCount"), result.CellCount);
        var regs = expected.GetProperty("returned");
        Assert.Equal(new Catalog.Registers((byte)I(regs, "A"), (byte)I(regs, "F"),
                (ushort)I(regs, "BC"), (ushort)I(regs, "DE"), (ushort)I(regs, "HL")), result.ReturnedRegisters);
        var actions = Convert.FromHexString(S(expected, "actionsHex"));
        Assert.Equal(actions.Length / 7, result.Actions.Count);
        for (var index = 0; index < result.Actions.Count; index++)
        {
            var bytes = actions.AsSpan(index * 7, 7);
            Assert.Equal(new Catalog.MapAction((Catalog.ActionKind)bytes[0],
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[1..]), bytes[3],
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]), bytes[6]), result.Actions[index]);
        }
    }

    private static void CheckSource(Catalog catalog, Catalog.Source source, JsonElement expected)
    {
        Assert.Equal(I(expected, "bank"), source.Bank);
        Assert.Equal(I(expected, "cpuAddress"), source.Address);
        Assert.Equal(I(expected, "romOffset"), source.RomOffset);
        Assert.Equal(I(expected, "bytes"), source.Bytes);
        Assert.Equal(S(expected, "sha256"), source.Sha256);
        Assert.Equal(S(expected, "hex"), Hex(catalog.ReadSource(source)));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3MapCopy.json")));
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hex(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(value);
    private static string Hash(ReadOnlySpan<byte> value) => Hex(SHA256.HashData(value));
}
