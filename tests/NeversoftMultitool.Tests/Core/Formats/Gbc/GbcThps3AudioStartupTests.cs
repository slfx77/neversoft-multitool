using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using AudioProgram = NeversoftMultitool.Core.Formats.Gbc.GbcThps3AudioProgram;
using Seq = NeversoftMultitool.Core.Formats.Gbc.GbcThps3Bank3DAudioSequencer;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3AudioStartupTests(TestPaths paths)
{
    [Fact]
    public void NativeUpdatesAndOriginalCommonTailEmitSeparateControlWithoutChangingRom()
    {
        var catalog = Catalog();
        var originalMemory = catalog.ReadBank3DSequencerMemory();
        using var golden = Golden();
        var cases = golden.RootElement.GetProperty("nativeCases").EnumerateArray()
            .Where(row => row.GetProperty("phase").GetString() == "Update")
            .Concat(golden.RootElement.GetProperty("sourceCases").EnumerateArray()).ToArray();
        Assert.Equal(9, cases.Length);
        foreach (var sample in cases)
        {
            var driver = Seq.Restore(catalog, Bytes(sample, "beforeHex").AsSpan(0, 111), 100);
            var hardware = Hardware(sample);
            var result = driver.AdvanceUpdate(new(hardware.Nr51, hardware.InterruptEnable));
            Assert.Equal(Bytes(sample, "afterHex")[..111], result.State.NativeBytes);
            EqualWrites(sample, result.Writes.Select(Write).Concat(result.CartridgeControlWrites.Select(Write)), 100);
            Assert.Equal(100ul + (ulong)sample.GetProperty("writes").GetArrayLength(), result.State.WriteOrdinal);
            var control = Assert.Single(result.CartridgeControlWrites);
            Assert.Equal((0x3D, 0x3D, 0x4541, 0, 0xE0),
                (control.CodeBank, control.MappedBank, (int)control.InstructionAddress, (int)control.Address, (int)control.Value));
            Assert.DoesNotContain(result.Writes, write => write.Register == 0);
            Assert.Equal(originalMemory, catalog.ReadBank3DSequencerMemory());
        }
    }

    [Fact]
    public void NativeDrainsAndReverseSwitchMatchFullStateWithExplicitObservedReadHardware()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("nativeCases").EnumerateArray()
                     .Where(row => row.GetProperty("phase").GetString() is "Drain" or "Switch"))
        {
            var program = Restore(catalog, sample, 700);
            var result = Invoke(program, sample);
            EqualProgram(sample, result, 700);
            var control = Assert.Single(result.CartridgeControlWrites);
            Assert.Equal(0x3D, control.MappedBank);
            Assert.Equal(0x3D, control.CodeBank);
            Assert.InRange(control.DriverCallIndex, 0, result.DriverCalls.Count - 1);
            Assert.Equal(0x4006, result.DriverCalls[control.DriverCallIndex].Entry);
            if (sample.GetProperty("phase").GetString() == "Switch")
            {
                // The native entry IF differs from its sole later read. Supply
                // that observed read explicitly; no hardware transition is inferred.
                Assert.Equal(0xE1, sample.GetProperty("nativeEntryHardware")[2].GetInt32());
                Assert.Equal(0xE0, sample.GetProperty("hardware")[2].GetInt32());
                Assert.Equal(708ul, control.Ordinal);
                Assert.Equal(739ul, result.State.WriteOrdinal);
                Assert.Equal(38, result.Writes.Count);
                Assert.Equal(0x3F, result.State.MappedBank);
            }
            count++;
        }
        Assert.Equal(8, count);
    }

    [Fact]
    public void ContinuousProgramCountsEarlierCartridgeWritesInLaterInterruptActions()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var samples = golden.RootElement.GetProperty("continuousProgram").EnumerateArray().ToArray();
        var program = Restore(catalog, samples[0], 200);
        ulong ordinal = 200;
        var actionCount = 0;
        foreach (var sample in samples)
        {
            var result = Invoke(program, sample);
            EqualProgram(sample, result, ordinal);
            foreach (var action in result.InterruptActions)
            {
                Assert.Equal(226ul, action.AfterWriteOrdinal);
                actionCount++;
            }
            ordinal = result.State.WriteOrdinal;
        }
        Assert.Equal(2, actionCount);
        Assert.Equal(236ul, ordinal);
    }

    [Fact]
    public void CumulativeWriteReadAndOrdinalBoundsRollBackWholeStartupCalls()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var update = golden.RootElement.GetProperty("nativeCases").EnumerateArray()
            .First(row => row.GetProperty("phase").GetString() == "Update");
        var bytes = Bytes(update, "beforeHex")[..111];
        var hardware = Hardware(update);
        var count = update.GetProperty("writes").GetArrayLength();
        var success = Seq.Restore(catalog, bytes, 900).AdvanceUpdate(new(hardware.Nr51, hardware.InterruptEnable),
            new(MaxRegisterWrites: count));
        foreach (var bounds in new[]
                 {
                     new Seq.ExecutionBounds(MaxRegisterWrites: count - 1),
                     new Seq.ExecutionBounds(MaxSourceReads: success.SourceReads - 1)
                 })
        {
            var driver = Seq.Restore(catalog, bytes, 900);
            Assert.Throws<InvalidDataException>(() => driver.AdvanceUpdate(new(hardware.Nr51, hardware.InterruptEnable), bounds));
            Assert.Equal(bytes, driver.CaptureState().NativeBytes);
            Assert.Equal(900ul, driver.CaptureState().WriteOrdinal);
        }
        var exhausted = Seq.Restore(catalog, bytes, ulong.MaxValue - (ulong)count + 1);
        Assert.Throws<InvalidDataException>(() => exhausted.AdvanceUpdate(new(hardware.Nr51, hardware.InterruptEnable)));
        Assert.Equal(bytes, exhausted.CaptureState().NativeBytes);
        Assert.Equal(ulong.MaxValue - (ulong)count + 1, exhausted.CaptureState().WriteOrdinal);
        var handoff = golden.RootElement.GetProperty("nativeCases").EnumerateArray()
            .Single(row => row.GetProperty("phase").GetString() == "Switch");
        var program = Restore(catalog, handoff, 20);
        Assert.Throws<InvalidDataException>(() => program.SwitchDriver(AudioProgram.DriverMode.Bank3F,
            Hardware(handoff), new(MaxHardwareWrites: 38)));
        Assert.Equal(Bytes(handoff, "beforeHex"), program.CaptureState().NativeBytes);
        Assert.Equal(20ul, program.CaptureState().WriteOrdinal);
        Assert.Equal(handoff.GetProperty("bank").GetInt32(), program.CaptureState().MappedBank);
        EqualProgram(handoff, program.SwitchDriver(AudioProgram.DriverMode.Bank3F,
            Hardware(handoff), new(MaxHardwareWrites: 39)), 20);
    }

    [Fact]
    public void CartridgeResultsAreImmutableAndStreamReturnsRequireCurrentBusOrdinal()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sample = golden.RootElement.GetProperty("nativeCases").EnumerateArray()
            .First(row => row.GetProperty("phase").GetString() == "Drain");
        var program = Restore(catalog, sample, 70);
        var boundary = program.CaptureWaveStreamBoundary();
        var result = program.ProcessQueuedRequests(Hardware(sample));
        Assert.Single(result.CartridgeControlWrites);
        Assert.Throws<NotSupportedException>(() => ((IList<AudioProgram.CartridgeControlWrite>)result.CartridgeControlWrites).Clear());
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState));
        var onlyOrdinalChanged = AudioProgram.Restore(catalog, boundary.ProgramState with
        {
            WriteOrdinal = boundary.ProgramState.WriteOrdinal + 1
        });
        Assert.Throws<InvalidDataException>(() => onlyOrdinalChanged.ApplyWaveStreamBoundary(boundary, boundary.StreamState));
        var current = program.CaptureWaveStreamBoundary();
        var returned = current.StreamState.NativeBytes.ToArray();
        returned[7] ^= 1;
        var merged = program.ApplyWaveStreamBoundary(current, current.StreamState with
        {
            NativeBytes = returned,
            WriteOrdinal = current.StreamState.WriteOrdinal + 1
        });
        Assert.Equal(result.State.NativeBytes.Take(0x67), merged.NativeBytes.Take(0x67));
        Assert.Equal(result.State.NativeBytes.Skip(0x6F), merged.NativeBytes.Skip(0x6F));
        Assert.Equal(result.State.WriteOrdinal + 1, merged.WriteOrdinal);
    }

    private static AudioProgram.OperationResult Invoke(AudioProgram program, JsonElement sample)
    {
        var hardware = Hardware(sample);
        return sample.GetProperty("entry").GetInt32() switch
        {
            0x2259 => program.ProcessQueuedRequests(hardware),
            0x22B2 => program.SwitchDriver(AudioProgram.DriverMode.Bank3F, hardware),
            0x21C6 => program.AppendRequest(sample.GetProperty("inputRegisters")[0].GetByte(),
                sample.GetProperty("inputRegisters")[1].GetByte(), hardware),
            _ => throw new InvalidDataException("Unexpected startup fixture operation")
        };
    }

    private static void EqualProgram(JsonElement sample, AudioProgram.OperationResult result, ulong ordinal)
    {
        Assert.Equal(Bytes(sample, "afterHex"), result.State.NativeBytes);
        Assert.Equal(sample.GetProperty("afterBank").GetInt32(), result.State.MappedBank);
        Assert.Equal(Hardware(sample, "hardwareAfter"), result.Hardware);
        EqualWrites(sample, result.Writes.Select(Write).Concat(result.CartridgeControlWrites.Select(Write)), ordinal);
        Assert.Equal(ordinal + (ulong)sample.GetProperty("writes").GetArrayLength(), result.State.WriteOrdinal);
        Assert.Equal(sample.GetProperty("interruptActions").EnumerateArray().Select(row =>
                (row.GetProperty("pc").GetInt32(), row.GetProperty("kind").GetString()!, ordinal + (ulong)row.GetProperty("afterWrites").GetInt32())),
            result.InterruptActions.Select(action => ((int)action.InstructionAddress,
                action.Kind == Seq.InterruptActionKind.Disable ? "DI" : "EI", action.AfterWriteOrdinal)));
    }

    private static void EqualWrites(JsonElement sample,
        IEnumerable<(ulong Ordinal, ushort Pc, ushort Address, byte Value, bool Cartridge)> actual, ulong ordinal)
    {
        var expected = sample.GetProperty("writes").EnumerateArray().Select(row =>
            (ordinal + row.GetProperty("ordinal").GetUInt64(), (ushort)row.GetProperty("pc").GetInt32(),
                (ushort)row.GetProperty("address").GetInt32(), row.GetProperty("value").GetByte(),
                row.GetProperty("kind").GetString() == "CartridgeControl"));
        Assert.Equal(expected, actual.OrderBy(row => row.Ordinal));
    }

    private static (ulong, ushort, ushort, byte, bool) Write(Seq.RegisterWrite row)
        => (row.Ordinal, row.InstructionAddress, row.Register, row.Value, false);
    private static (ulong, ushort, ushort, byte, bool) Write(Seq.CartridgeControlWrite row)
        => (row.Ordinal, row.InstructionAddress, row.Address, row.Value, true);
    private static (ulong, ushort, ushort, byte, bool) Write(AudioProgram.RegisterWrite row)
        => (row.Ordinal, row.InstructionAddress, row.Register, row.Value, false);
    private static (ulong, ushort, ushort, byte, bool) Write(AudioProgram.CartridgeControlWrite row)
        => (row.Ordinal, row.InstructionAddress, row.Address, row.Value, true);
    private static byte[] Bytes(JsonElement sample, string field) => Convert.FromHexString(sample.GetProperty(field).GetString()!);
    private static AudioProgram.HardwareInputs Hardware(JsonElement sample, string field = "hardware")
    {
        var values = sample.GetProperty(field);
        return new(values[0].GetByte(), values[1].GetByte(), values[2].GetByte());
    }
    private static AudioProgram Restore(GbcThps3AudioCatalog catalog, JsonElement sample, ulong ordinal)
        => AudioProgram.Restore(catalog, Bytes(sample, "beforeHex"), sample.GetProperty("bank").GetInt32(), ordinal);
    private GbcThps3AudioCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "GBC cartridge unavailable");
        return GbcThps3AudioCatalog.Load(File.ReadAllBytes(path));
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioStartup.json")));
}
