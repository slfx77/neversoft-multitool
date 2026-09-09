using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1SpriteTimelineTests(TestPaths paths)
{
    [Fact]
    public void CompleteSourceCensusMatchesIndependentRootsCommandsHandlersAndControlEdges()
    {
        var rom = Rom();
        var catalog = GbcThps1SpriteProgramCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var source = golden.RootElement.GetProperty("sourceCensus");
        Assert.Equal(S(golden.RootElement, "romSha256"), catalog.RomSha256);
        Assert.Equal(88, catalog.Programs.Count);
        Assert.Equal(872, catalog.Commands.Count);
        Assert.Equal(36, catalog.Handlers.Count);
        Assert.Equal(21, catalog.Handlers.Count(value => value.Used));
        CheckSource(source.GetProperty("rootTable"), catalog.RootTable, catalog);
        CheckSource(source.GetProperty("programRegion"), catalog.ProgramRegion, catalog);
        CheckSource(source.GetProperty("dispatchTable"), catalog.DispatchTable, catalog);
        CheckSource(source.GetProperty("timerRootTable"), catalog.TimerRootTable, catalog);
        CheckSource(source.GetProperty("timerProgram"), catalog.TimerProgram, catalog);
        var commands = source.GetProperty("commands");
        foreach (var (actual, index) in catalog.Commands.Select((value, index) => (value, index)))
        {
            var expected = commands[index];
            Assert.Equal(I(expected, "address"), actual.Address);
            Assert.Equal(I(expected, "opcode"), actual.Opcode);
            Assert.Equal(S(expected, "name"), actual.Name);
            CheckSource(expected.GetProperty("source"), actual.Source, catalog);
            Assert.Equal(Convert.FromHexString(S(expected, "hex")), catalog.ReadSource(actual.Source));
            Assert.Same(actual, catalog.GetCommand(actual.Address));
        }

        foreach (var (actual, index) in catalog.Handlers.Select((value, index) => (value, index)))
        {
            var expected = source.GetProperty("dispatch")[index];
            Assert.Equal(I(expected, "opcode"), actual.Opcode);
            Assert.Equal(S(expected, "name"), actual.Name);
            Assert.Equal(I(expected, "operandBytes"), actual.OperandBytes);
            Assert.Equal(I(expected, "handler"), actual.Address);
            Assert.Equal(expected.GetProperty("used").GetBoolean(), actual.Used);
        }

        foreach (var actual in catalog.Programs)
        {
            var expected = source.GetProperty("programs")[actual.Index];
            Assert.Equal(I(expected, "index"), actual.Index);
            Assert.Equal(I(expected, "address"), actual.Address);
            Assert.Equal(I(expected, "address") == 0, actual.IsNull);
            Assert.Equal(S(expected, "outcome"), actual.ControlOutcome);
            CheckSource(expected.GetProperty("pointer"), actual.Pointer, catalog);
            Assert.Equal(expected.GetProperty("commands").EnumerateArray().Select(value => value.GetUInt16()),
                actual.ControlCommands);
            Assert.Equal(expected.GetProperty("dynamicEdges").EnumerateArray().Select(value =>
                    (I(value, "source"), I(value, "target"), I(value, "remaining"))),
                actual.DynamicEdges.Select(value => ((int)value.Source, (int)value.Target, (int)value.Remaining)));
        }

        Assert.Equal(source.GetProperty("staticEdges").EnumerateArray()
                .Select(value => (I(value, "source"), I(value, "target"))).OrderBy(value => value.Item1)
                .ThenBy(value => value.Item2),
            catalog.StaticEdges.Select(value => ((int)value.Source, (int)value.Target)));
        Assert.Equal(72, catalog.Programs.Count(value => value.ControlOutcome == "stop"));
        Assert.Equal(7, catalog.Programs.Count(value => value.ControlOutcome == "clearObject"));
        Assert.Equal(8, catalog.Programs.Count(value => value.ControlOutcome == "repeatedControlState"));
        Assert.True(catalog.Programs[2].IsNull);

        var expectedSources = commands.EnumerateArray().Select(value => value.GetProperty("source"))
            .Concat(source.GetProperty("programs").EnumerateArray().Select(value => value.GetProperty("pointer")))
            .Concat([
                source.GetProperty("rootTable"), source.GetProperty("programRegion"),
                source.GetProperty("dispatchTable"),
                source.GetProperty("timerRootTable"), source.GetProperty("timerProgram")
           ])
            .Select(value => (I(value, "romOffset"), I(value, "bytes"))).Append((0x2C7C, 0x2F5B - 0x2C7C)).ToHashSet();
        Assert.Equal(expectedSources.OrderBy(value => value.Item1).ThenBy(value => value.Item2),
            catalog.Sources.Select(value => (value.RomOffset, value.Bytes)).OrderBy(value => value.RomOffset)
                .ThenBy(value => value.Bytes));
        foreach (var entry in catalog.Sources)
        {
            Assert.Equal(rom.AsSpan(entry.RomOffset, entry.Bytes).ToArray(), catalog.ReadSource(entry));
            Assert.Equal(Hash(catalog.ReadSource(entry)), entry.Sha256);
        }
    }

    [Fact]
    public void All1962OriginalInstructionAndNativeCallsMatchIndependentStateAndRequestOrder()
    {
        var catalog = GbcThps1SpriteProgramCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        var lengths = SourceLengths(root);
        Assert.Equal(1279, I(root, "sourceCases"));
        Assert.Equal(683, I(root, "nativeCases"));
        Assert.Equal(87469, I(root, "sourceOriginalInstructions"));
        Assert.Equal(30203, I(root, "nativeOriginalInstructions"));
        var sourceCount = 0;
        var nativeCount = 0;
        var sourceStarts = new HashSet<ushort>();
        var selectors = new HashSet<int>();
        var opcodes = new HashSet<byte>();
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var ordinal = (ulong)(sourceCount + nativeCount) * 3;
            var sequencer = GbcThps1SpriteSequencer.Restore(catalog, Contract(row, "before"), ordinal);
            CheckCall(row, sequencer, lengths, ordinal);
            if (S(row, "kind") == "nativePair")
            {
                nativeCount++;
            }
            else
            {
                sourceCount++;
            }

            if (S(row, "kind") == "sourceCommandStart")
            {
                sourceStarts.Add(row.GetProperty("sourceAddress").GetUInt16());
            }

            if (S(row, "kind") == "sourceSelectorInitialize")
            {
                selectors.Add(I(row, "selector"));
            }

            foreach (var command in row.GetProperty("commands").EnumerateArray())
            {
                opcodes.Add(command.GetProperty("opcode").GetByte());
            }
        }

        Assert.Equal(1279, sourceCount);
        Assert.Equal(683, nativeCount);
        Assert.Equal(catalog.Commands.Select(value => value.Address), sourceStarts.Order());
        Assert.Equal(catalog.Programs.Where(value => !value.IsNull).Select(value => value.Index), selectors.Order());
        Assert.Equal(catalog.Handlers.Where(value => value.Used).Select(value => value.Opcode), opcodes.Order());
    }

    [Fact]
    public void BothCountedLoopsRetainOriginalCallContinuityThroughTheirFinalStop()
    {
        var catalog = GbcThps1SpriteProgramCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var lengths = SourceLengths(golden.RootElement);
        foreach (var (selector, expectedCalls) in new[] { (4, 71), (42, 109) })
        {
            var rows = golden.RootElement.GetProperty("cases").EnumerateArray()
                .Where(value => S(value, "name").StartsWith($"sequence_{selector}_", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(expectedCalls, rows.Length);
            var sequencer = GbcThps1SpriteSequencer.Restore(catalog, Contract(rows[0], "before"));
            ulong ordinal = 0;
            foreach (var row in rows)
            {
                // Every expected input comes from the prior original SM83 call.
                // Native gameplay cases instead retain their independent inputs.
                Assert.Equal(Contract(row, "before"), sequencer.CaptureState().CopyNativeBytes());
                CheckCall(row, sequencer, lengths, ordinal);
                ordinal += (ulong)row.GetProperty("commands").GetArrayLength();
            }

            Assert.Equal(0, sequencer.CaptureState().Phase);
            Assert.Equal(0, sequencer.CaptureState().LoopCounter);
        }
    }

    [Fact]
    public void CatalogSnapshotsAndRestoredContractsOwnTheirBytes()
    {
        var rom = Rom();
        var catalog = GbcThps1SpriteProgramCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var row = Find(golden, "selector_04");
        var input = Contract(row, "before");
        var expected = (byte[])input.Clone();
        var sequencer = GbcThps1SpriteSequencer.Restore(catalog, input, 27);
        Array.Fill(rom, (byte)0);
        Array.Fill(input, (byte)0);
        var snapshot = sequencer.CaptureState();
        Assert.Equal(expected, snapshot.CopyNativeBytes());
        Array.Fill(snapshot.CopyNativeBytes(), (byte)0);
        Array.Fill(snapshot.CopyObjectBytes(), (byte)0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)GbcThps1SpriteSequencer.GlobalAddresses)[0] = 0);
        var result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
        Assert.Equal(expected, snapshot.CopyNativeBytes());
        Assert.Equal(27UL, snapshot.CommandOrdinal);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteSequencer.CommandVisit>)result.Commands).Clear());
        var restored = GbcThps1SpriteSequencer.Restore(catalog, snapshot);
        Assert.Equal(expected, restored.CaptureState().CopyNativeBytes());
        Assert.Equal(27UL, restored.CaptureState().CommandOrdinal);
        restored.RestoreNativeState(Contract(row, "after"), 99);
        Assert.Equal(99UL, restored.CaptureState().CommandOrdinal);
        Assert.Equal(expected, snapshot.CopyNativeBytes());
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.ReadGlobal(0xC042));

        foreach (var entry in catalog.Sources)
        {
            var copy = catalog.ReadSource(entry);
            Array.Fill(copy, (byte)0);
            Assert.Equal(entry.Sha256, Hash(catalog.ReadSource(entry)));
        }

        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteProgramCatalog.Program>)catalog.Programs).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteProgramCatalog.Command>)catalog.Commands).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteProgramCatalog.Handler>)catalog.Handlers).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)catalog.Programs[4].ControlCommands).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteProgramCatalog.LoopEdge>)catalog.Programs[4].DynamicEdges).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteProgramCatalog.Source>)catalog.Sources).Clear());
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.RootTable with { Bytes = 1 }));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.RootTable with { RomOffset = 0 }));
        Assert.Throws<ArgumentException>(() =>
            catalog.ReadSource(catalog.RootTable with { Sha256 = new string('0', 64) }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<InvalidDataException>(() => catalog.GetCommand(0x553C));
        Assert.Throws<InvalidDataException>(() => GbcThps1SpriteProgramCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps1SpriteProgramCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps1SpriteProgramCatalog.Load([], new CancellationToken(true)));
    }

    [Fact]
    public void CommandSourceAndOrdinalBudgetsRollbackEveryEarlierMutation()
    {
        var catalog = GbcThps1SpriteProgramCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var row = Find(golden, "selector_04");
        var before = Contract(row, "before");
        var sequencer = GbcThps1SpriteSequencer.Restore(catalog, before, 71);
        foreach (var bounds in new[]
                 {
                     new GbcThps1SpriteSequencer.ExecutionBounds(1),
                     new GbcThps1SpriteSequencer.ExecutionBounds(2),
                     new GbcThps1SpriteSequencer.ExecutionBounds(MaxSourceRecordBytes: 1),
                     new GbcThps1SpriteSequencer.ExecutionBounds(MaxSourceRecordBytes: 6)
                 })
        {
            Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(bounds, TestContext.Current.CancellationToken));
            Assert.Equal(before, sequencer.CaptureState().CopyNativeBytes());
            Assert.Equal(71UL, sequencer.CaptureState().CommandOrdinal);
        }

        foreach (var bounds in new[]
                 {
                     new GbcThps1SpriteSequencer.ExecutionBounds(0),
                     new GbcThps1SpriteSequencer.ExecutionBounds(4097),
                     new GbcThps1SpriteSequencer.ExecutionBounds(MaxSourceRecordBytes: 0),
                     new GbcThps1SpriteSequencer.ExecutionBounds(MaxSourceRecordBytes: 16385)
                 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.AdvanceCall(bounds, TestContext.Current.CancellationToken));
        }

        Assert.Throws<OperationCanceledException>(() => sequencer.AdvanceCall(token: new CancellationToken(true)));
        Assert.Equal(before, sequencer.CaptureState().CopyNativeBytes());
        var result = sequencer.AdvanceCall(new GbcThps1SpriteSequencer.ExecutionBounds(3, 7), TestContext.Current.CancellationToken);
        Assert.Equal(Contract(row, "after"), result.State.CopyNativeBytes());
        Assert.Equal(7, result.SourceRecordBytes);
        Assert.Equal(74UL, result.State.CommandOrdinal);
        sequencer.RestoreNativeState(before, ulong.MaxValue - 1);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
        Assert.Equal(before, sequencer.CaptureState().CopyNativeBytes());
        Assert.Equal(ulong.MaxValue - 1, sequencer.CaptureState().CommandOrdinal);
        sequencer.RestoreNativeState(before, ulong.MaxValue - 3);
        Assert.Equal(ulong.MaxValue, sequencer.AdvanceCall(token: TestContext.Current.CancellationToken).State.CommandOrdinal);
        var atLimit = sequencer.CaptureState().CopyNativeBytes();
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
        Assert.Equal(atLimit, sequencer.CaptureState().CopyNativeBytes());
        Assert.Equal(ulong.MaxValue, sequencer.CaptureState().CommandOrdinal);
    }

    [Fact]
    public void InvalidSelectorsPointersAndSlotsRejectWithoutPublishingPartialState()
    {
        var catalog = GbcThps1SpriteProgramCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var initial = Contract(Find(golden, "selector_04"), "before");
        var invalid = new List<byte[]>();
        foreach (var selector in new byte[] { 2, 88, 255 })
        {
            var state = (byte[])initial.Clone();
            state[15] = selector;
            invalid.Add(state);
        }

        foreach (var phase in new byte[] { 0, 3, 255 })
        {
            var state = (byte[])initial.Clone();
            state[14] = phase;
            invalid.Add(state);
        }

        foreach (var pc in new ushort[] { 0, 0x553C, 0x5BD6, 0xFFFF })
        {
            var state = (byte[])initial.Clone();
            state[14] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(15), pc);
            invalid.Add(state);
        }

        var art = Contract(Find(golden, "command_554E"), "before");
        art[29] = 4;
        invalid.Add(art);
        var palette = Contract(Find(golden, "command_578B"), "before");
        palette[29] = 8;
        invalid.Add(palette);
        // Flash succeeds locally, then the following art request rejects slot 4.
        // The earlier palette write and producer flags must also roll back.
        var lateArt = Contract(Find(golden, "command_5779"), "before");
        lateArt[29] = 4;
        invalid.Add(lateArt);
        var loop = Contract(Find(golden, "loop_5552_counter_2"), "before");
        loop[19] = loop[20] = 0;
        invalid.Add(loop);
        foreach (var state in invalid)
        {
            var sequencer = GbcThps1SpriteSequencer.Restore(catalog, state, 19);
            Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
            Assert.Equal(state, sequencer.CaptureState().CopyNativeBytes());
            Assert.Equal(19UL, sequencer.CaptureState().CommandOrdinal);
        }

        var valid = GbcThps1SpriteSequencer.Restore(catalog, initial, 11);
        foreach (var length in new[] { 0, 35, 152, 186, 188 })
        {
            Assert.Throws<ArgumentException>(() => valid.RestoreNativeState(new byte[length]));
            Assert.Throws<ArgumentException>(() => GbcThps1SpriteSequencer.Restore(catalog, new byte[length]));
            Assert.Equal(initial, valid.CaptureState().CopyNativeBytes());
            Assert.Equal(11UL, valid.CaptureState().CommandOrdinal);
        }
    }

    private static void CheckCall(JsonElement row, GbcThps1SpriteSequencer sequencer,
        Dictionary<ushort, int> sourceLengths, ulong ordinal)
    {
        var expectedBefore = Contract(row, "before");
        var result = sequencer.AdvanceCall();
        var expectedAfter = Contract(row, "after");
        Assert.True(expectedAfter.SequenceEqual(result.State.CopyNativeBytes()), $"State differs for {S(row, "name")}");
        Assert.Equal(expectedAfter, sequencer.CaptureState().CopyNativeBytes());
        Assert.Equal(Convert.FromHexString(S(row, "afterObjectHex")), result.State.CopyObjectBytes());
        Assert.Equal(expectedAfter[14], result.State.Phase);
        Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(expectedAfter.AsSpan(15)),
            result.State.ScriptAddressOrSelector);
        Assert.Equal(expectedAfter[17], result.State.WaitCounter);
        Assert.Equal(expectedAfter[18], result.State.LoopCounter);
        Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(expectedAfter.AsSpan(19)), result.State.LoopStart);
        var expectedCommands = row.GetProperty("commands");
        Assert.Equal(expectedCommands.GetArrayLength(), result.Commands.Count);
        var sourceBytes = expectedBefore[14] == 1 ? 2 : 0;
        foreach (var (actual, index) in result.Commands.Select((value, index) => (value, index)))
        {
            var expected = expectedCommands[index];
            Assert.Equal(ordinal + (ulong)index, actual.Ordinal);
            Assert.Equal(I(expected, "address"), actual.Address);
            Assert.Equal(I(expected, "opcode"), actual.Opcode);
            Assert.Equal(S(expected, "name"), actual.Name);
            Assert.Equal(OptionalString(expected, "outcome"), actual.Outcome);
            Assert.Equal(OptionalByte(expected, "externalSoundRequest"), actual.ExternalSoundRequest);
            sourceBytes += sourceLengths[actual.Address];
        }

        Assert.Equal(sourceBytes, result.SourceRecordBytes);
        Assert.Equal(ordinal + (ulong)result.Commands.Count, result.State.CommandOrdinal);
        Assert.Equal(OptionalString(expectedCommands[expectedCommands.GetArrayLength() - 1], "outcome"),
            result.ReturnReason);
        Assert.Equal(
            row.GetProperty("externalServices").EnumerateArray()
                .Select(value => (I(value, "afterCommand"), I(value, "selector"))),
            result.Commands.Select((value, index) => (value, index))
                .Where(pair => pair.value.ExternalSoundRequest.HasValue)
                .Select(pair => (pair.index, (int)pair.value.ExternalSoundRequest!.Value)));
        foreach (var (address, index) in
                 GbcThps1SpriteSequencer.GlobalAddresses.Select((value, index) => (value, index)))
        {
            Assert.Equal(expectedAfter[35 + index], result.State.ReadGlobal(address));
        }
    }

    private static byte[] Contract(JsonElement row, string phase)
    {
        var addresses = row.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetUInt16())
            .ToArray();
        var values = Convert.FromHexString(S(row, phase + "ContractHex"));
        var objectAddress = I(row, "objectAddress");
        var objectBytes = Convert.FromHexString(S(row, phase + "ObjectHex"));
        Assert.Equal(187, values.Length);
        Assert.Equal(187, addresses.Length);
        Assert.Equal(35, objectBytes.Length);
        Assert.Equal(187, addresses.Distinct().Count());
        var map = addresses.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second);
        Assert.Equal(objectBytes, Enumerable.Range(objectAddress, 35).Select(address => map[(ushort)address]));
        var globalAddresses = addresses.Where(address => address < objectAddress || address >= objectAddress + 35)
            .Order().ToArray();
        Assert.Equal(152, globalAddresses.Length);
        Assert.Equal(globalAddresses, GbcThps1SpriteSequencer.GlobalAddresses);
        return [.. objectBytes, .. globalAddresses.Select(address => map[address])];
    }

    private static Dictionary<ushort, int> SourceLengths(JsonElement root)
    {
        return root.GetProperty("sourceCensus").GetProperty("commands")
            .EnumerateArray().ToDictionary(value => value.GetProperty("address").GetUInt16(),
                value => S(value, "hex").Length / 2);
    }

    private static void CheckSource(JsonElement expected, GbcThps1SpriteProgramCatalog.Source actual,
        GbcThps1SpriteProgramCatalog catalog)
    {
        Assert.Equal(I(expected, "bank"), actual.Bank);
        Assert.Equal(I(expected, "address"), actual.Address);
        Assert.Equal(I(expected, "romOffset"), actual.RomOffset);
        Assert.Equal(I(expected, "bytes"), actual.Bytes);
        Assert.Equal(S(expected, "sha256"), actual.Sha256);
        Assert.Equal(S(expected, "sha256"), Hash(catalog.ReadSource(actual)));
    }

    private static JsonElement Find(JsonDocument document, string name)
    {
        return document.RootElement.GetProperty("cases")
            .EnumerateArray().Single(value => S(value, "name") == name);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1SpriteTimeline.json")));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string? OptionalString(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out var property) ? property.GetString() : null;
    }

    private static byte? OptionalByte(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out var property) ? property.GetByte() : null;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}