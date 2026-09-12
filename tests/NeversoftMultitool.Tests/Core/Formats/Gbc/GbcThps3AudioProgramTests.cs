using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using AudioProgram = NeversoftMultitool.Core.Formats.Gbc.GbcThps3AudioProgram;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3AudioProgramTests(TestPaths paths)
{
    [Fact]
    public void OriginalWrapperCasesMatchFullStateHardwareAndEveryNestedDriverBoundary()
    {
        var catalog = Catalog();
        using var golden = Golden();
        Assert.Equal(catalog.RomSha256, golden.RootElement.GetProperty("romSha256").GetString());
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("sourceCases").EnumerateArray())
        {
            var program = Restore(catalog, sample, 123);
            var result = Execute(program, sample);
            EqualSample(sample, result, 123);
            var expectedCalls = sample.GetProperty("driverCalls").EnumerateArray().ToArray();
            Assert.Equal(expectedCalls.Length, result.DriverCalls.Count);
            for (var index = 0; index < expectedCalls.Length; index++)
            {
                var expected = expectedCalls[index];
                var actual = result.DriverCalls[index];
                Assert.Equal(index, actual.Index);
                Assert.Equal(expected.GetProperty("bank").GetInt32(), actual.Bank);
                Assert.Equal(expected.GetProperty("entry").GetInt32(), actual.Entry);
                Assert.Equal(expected.GetProperty("selector").ValueKind == JsonValueKind.Null
                    ? (int?)null : expected.GetProperty("selector").GetInt32(), actual.Selector);
                Assert.Equal(Bytes(expected, "beforeHex"), actual.Before.NativeBytes.Take(111));
                Assert.Equal(Bytes(expected, "afterHex"), actual.After.NativeBytes.Take(111));
                Assert.Equal(actual.Before.NativeBytes.Skip(111), actual.After.NativeBytes.Skip(111));
            }
            count++;
        }
        Assert.Equal(2488, count);
    }

    [Fact]
    public void NativeWrapperScopesMatchIncludingTheUninterruptedForwardModeSwitch()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        var switches = 0;
        foreach (var sample in golden.RootElement.GetProperty("nativeCases").EnumerateArray())
        {
            var result = Execute(Restore(catalog, sample, 500), sample);
            EqualSample(sample, result, 500);
            if (Bytes(sample, "beforeHex")[114] != result.State.NativeBytes[114])
            {
                Assert.Equal(2494, sample.GetProperty("frame").GetInt32());
                Assert.Equal(0x22B2, sample.GetProperty("entry").GetInt32());
                Assert.Equal(38, result.Writes.Count);
                switches++;
            }
            count++;
        }
        Assert.Equal(737, count);
        Assert.Equal(1, switches);
        var exclusions = golden.RootElement.GetProperty("excludedNativeScopes").EnumerateArray().ToArray();
        Assert.Equal(26, exclusions.Length);
        Assert.Equal(15, exclusions.Count(row => row.TryGetProperty("targetAddress", out _)));
        Assert.Equal(11, exclusions.Count(row => row.TryGetProperty("interrupts", out _)));
    }

    [Fact]
    public void ExplicitNativeTimerMergesPreserveAllOtherProgramBytesAndMapping()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("nativeStreamTimers").EnumerateArray())
        {
            var program = Restore(catalog, sample, 1000);
            var before = program.CaptureState();
            var boundary = program.CaptureWaveStreamBoundary();
            var stream = GbcThps3WaveStream.Restore(catalog, boundary.StreamState);
            var serviced = stream.ServiceTimer(before.MappedBank, true,
                cancellationToken: TestContext.Current.CancellationToken);
            var merged = program.ApplyWaveStreamBoundary(boundary, serviced.State, TestContext.Current.CancellationToken);
            Assert.Equal(Bytes(sample, "afterHex"), merged.NativeBytes);
            Assert.Equal(before.NativeBytes.Take(103), merged.NativeBytes.Take(103));
            Assert.Equal(before.NativeBytes.Skip(111), merged.NativeBytes.Skip(111));
            Assert.Equal(sample.GetProperty("afterBank").GetInt32(), merged.MappedBank);
            Assert.Equal(serviced.State.WriteOrdinal, merged.WriteOrdinal);
            Assert.Equal(Writes(sample), serviced.Writes.Select(row => (row.InstructionAddress, row.Register, row.Value)));
            count++;
        }
        Assert.Equal(1413, count);
    }

    [Fact]
    public void FullQueueRetainsSelectorAndStopChangesWhileEqualityPrecedesEnableChecks()
    {
        var catalog = Catalog();
        var selector = catalog.GameSelectors.First(row => row.UpdatesRetainedSelection);
        var bytes = NativeInput(0x80);
        bytes[111] = bytes[112] = 1;
        bytes[113] = 255;
        bytes[119] = 16;
        bytes[120] = bytes[121] = 0;
        var program = AudioProgram.Restore(catalog, bytes, 0x3D, 77);
        var selection = program.SelectGameSound(selector.Index, new(0xBB, 1, 0xE0));
        Assert.Equal(AudioProgram.SelectionDisposition.QueueFull, selection.Selection);
        Assert.Equal(selector.Index, selection.State.NativeBytes[113]);
        Assert.False(Assert.Single(selection.Appends).Accepted);
        Assert.Equal(77ul, selection.State.WriteOrdinal);
        Assert.Equal(bytes.Skip(114), selection.State.NativeBytes.Skip(114));
        var stopped = program.EnqueueStop(new(0xBB, 1, 0xE0));
        Assert.Equal(255, stopped.State.NativeBytes[113]);
        Assert.False(Assert.Single(stopped.Appends).Accepted);
        bytes[111] = bytes[112] = 0;
        bytes[113] = (byte)selector.Index;
        program = AudioProgram.Restore(catalog, bytes, 0x3D);
        var same = program.SelectGameSound(selector.Index, new());
        Assert.Equal(AudioProgram.SelectionDisposition.SameSelection, same.Selection);
        Assert.Equal(0, same.SourceReads);
        Assert.Empty(same.Appends);
        var other = (selector.Index + 1) % GbcThps3AudioCatalog.GameSelectorCount;
        var disabled = program.SelectGameSound(other, new());
        Assert.Equal(AudioProgram.SelectionDisposition.Disabled, disabled.Selection);
        Assert.Empty(disabled.Appends);
        Assert.Equal(bytes, program.CaptureState().NativeBytes);
    }

    [Fact]
    public void BoundedDrainsAndMalformedQueuesRollbackStateMappingAndOrdinal()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sample = golden.RootElement.GetProperty("sourceCases").EnumerateArray()
            .First(row => row.GetProperty("entry").GetInt32() == 0x2259
                && row.GetProperty("driverCalls").GetArrayLength() > 4);
        foreach (var bounds in new[]
                 {
                     new AudioProgram.ExecutionBounds(MaxHardwareWrites: 1),
                     new AudioProgram.ExecutionBounds(MaxSourceReads: 1),
                     new AudioProgram.ExecutionBounds(MaxDriverCalls: 1)
                 })
        {
            var program = Restore(catalog, sample, 40);
            var before = program.CaptureState();
            Assert.Throws<InvalidDataException>(() => program.ProcessQueuedRequests(Hardware(sample), bounds));
            EqualState(before, program.CaptureState());
        }
        foreach (var ordinal in new[] { ulong.MaxValue, ulong.MaxValue - 1 })
        {
            var program = Restore(catalog, sample, ordinal);
            var before = program.CaptureState();
            Assert.Throws<InvalidDataException>(() => program.ProcessQueuedRequests(Hardware(sample)));
            EqualState(before, program.CaptureState());
        }
        var canceled = Restore(catalog, sample, 2);
        var canceledBefore = canceled.CaptureState();
        Assert.Throws<OperationCanceledException>(() => canceled.ProcessQueuedRequests(Hardware(sample),
            cancellationToken: new CancellationToken(true)));
        EqualState(canceledBefore, canceled.CaptureState());
        foreach (var failure in new[] { "count", "command", "selector", "appendPointer" })
        {
            var bytes = Bytes(sample, "beforeHex");
            bytes[114] = 0;
            bytes[118] = 1;
            bytes[119] = 1;
            bytes[120] = 0x81;
            bytes[121] = 0xC9;
            bytes[122] = 0;
            bytes[123] = 0;
            switch (failure)
            {
                case "count":
                    bytes[119] = 17;
                    break;
                case "command":
                    bytes[123] = 5;
                    break;
                case "selector":
                    bytes[122] = 7;
                    break;
                case "appendPointer":
                    bytes[120] = 0;
                    break;
            }
            var program = AudioProgram.Restore(catalog, bytes, 2, 99);
            var before = program.CaptureState();
            if (failure == "appendPointer")
            {
                Assert.Throws<InvalidDataException>(() => program.AppendRequest(3, 0, new()));
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => program.ProcessQueuedRequests(new()));
            }
            EqualState(before, program.CaptureState());
        }
    }

    [Fact]
    public void OtherUnderlyingPointersRemainTransactionalAfterStartupBoundaryPromotion()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("rejectedNativeBoundaries").EnumerateArray())
        {
            Assert.Equal(0x4541, sample.GetProperty("sourcePc").GetInt32());
            Assert.Equal(0, sample.GetProperty("targetAddress").GetInt32());
            Assert.Equal(0xE0, sample.GetProperty("sourceWriteValue").GetInt32());
            var unowned = Bytes(sample, "beforeHex");
            unowned[0x5F] = 1;
            var program = AudioProgram.Restore(catalog, unowned, sample.GetProperty("bank").GetInt32(), 900);
            var before = program.CaptureState();
            Assert.Throws<InvalidDataException>(() => Execute(program, sample));
            EqualState(before, program.CaptureState());
            count++;
        }
        Assert.Equal(8, count);
    }

    [Fact]
    public void StreamMergeRejectsChangedWrapperBytesMappingOrdinalsAndCanceledReturns()
    {
        var catalog = Catalog();
        var bytes = NativeInput(0x80);
        bytes[118] = 1;
        bytes[119] = 0;
        bytes[120] = 0x7F;
        bytes[121] = 0xC9;
        bytes[115] = 1;
        var program = AudioProgram.Restore(catalog, bytes, 0x3D, 80);
        var boundary = program.CaptureWaveStreamBoundary();
        program.EnqueuePause(new());
        Assert.Equal(boundary.ProgramState.NativeBytes.Take(111), program.CaptureState().NativeBytes.Take(111));
        Assert.Equal(boundary.ProgramState.WriteOrdinal, program.CaptureState().WriteOrdinal);
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState));
        program = AudioProgram.Restore(catalog, bytes, 0x3D, 80);
        boundary = program.CaptureWaveStreamBoundary();
        program.ProcessQueuedRequests(new());
        Assert.Equal(boundary.ProgramState.NativeBytes, program.CaptureState().NativeBytes);
        Assert.Equal(82ul, program.CaptureState().WriteOrdinal);
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState));
        program = AudioProgram.Restore(catalog, bytes, 0x3D, 80);
        boundary = program.CaptureWaveStreamBoundary();
        var before = program.CaptureState();
        var wrongMapping = boundary with { ProgramState = boundary.ProgramState with { MappedBank = 2 } };
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(wrongMapping, boundary.StreamState));
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState with { WriteOrdinal = 79 }));
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState with { RomSha256 = "wrong" }));
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState with { NativeBytes = new byte[7] }));
        Assert.Throws<OperationCanceledException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState,
            new CancellationToken(true)));
        EqualState(before, program.CaptureState());
        bytes[114] = 0;
        Assert.Throws<InvalidDataException>(() => AudioProgram.Restore(catalog, bytes, 0x3F).CaptureWaveStreamBoundary());
    }

    [Fact]
    public void SnapshotsResultsAndReturnedStreamBuffersAreIsolated()
    {
        var catalog = Catalog();
        var bytes = NativeInput(0x80);
        var expected = (byte[])bytes.Clone();
        var program = AudioProgram.Restore(catalog, bytes, 0x3D, 12);
        Array.Fill(bytes, (byte)0xA5);
        Assert.Equal(expected, program.CaptureState().NativeBytes);
        var snapshot = program.CaptureState();
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 9);
        var boundary = program.CaptureWaveStreamBoundary();
        var returned = boundary.StreamState.NativeBytes.ToArray();
        returned[6] ^= 0xA5;
        var merged = program.ApplyWaveStreamBoundary(boundary, boundary.StreamState with { NativeBytes = returned });
        Array.Fill(returned, (byte)0xCC);
        Assert.Equal(merged.NativeBytes, program.CaptureState().NativeBytes);
        Assert.Equal(expected, snapshot.NativeBytes);
        using var golden = Golden();
        var sample = golden.RootElement.GetProperty("sourceCases").EnumerateArray()
            .First(row => row.GetProperty("driverCalls").GetArrayLength() > 1);
        program = Restore(catalog, sample);
        var result = Execute(program, sample);
        Assert.Throws<NotSupportedException>(() => ((IList<AudioProgram.RegisterWrite>)result.Writes).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<AudioProgram.DriverCall>)result.DriverCalls).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)result.DriverCalls[0].Before.NativeBytes)[0] = 2);
        var resultBytes = result.State.NativeBytes.ToArray();
        program.EnqueuePause(new());
        Assert.Equal(resultBytes, result.State.NativeBytes);
    }

    [Fact]
    public void InvalidPublicInputsAndIncompatibleSnapshotsDoNotChangeState()
    {
        var catalog = Catalog();
        var bytes = NativeInput(0x80);
        var program = AudioProgram.Restore(catalog, bytes, 0x3D);
        var before = program.CaptureState();
        Assert.Throws<ArgumentException>(() => AudioProgram.Restore(catalog, new byte[153], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioProgram.Restore(catalog, bytes, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioProgram.Restore(catalog, bytes, 64));
        Assert.Throws<InvalidDataException>(() => AudioProgram.Restore(catalog, before with { RomSha256 = "wrong" }));
        Assert.Throws<InvalidDataException>(() => AudioProgram.Restore(catalog, before with { NativeBytes = new byte[155] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.SelectGameSound(-1, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.SelectGameSound(43, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.SwitchDriver((AudioProgram.DriverMode)1, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.ProcessQueuedRequests(new(), new(MaxSourceReads: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.ProcessQueuedRequests(new(), new(MaxHardwareWrites: 65537)));
        Assert.Throws<ArgumentOutOfRangeException>(() => program.ProcessQueuedRequests(new(), new(MaxDriverCalls: 0)));
        EqualState(before, program.CaptureState());
    }

    private static AudioProgram.OperationResult Execute(AudioProgram program, JsonElement sample)
    {
        var entry = sample.GetProperty("entry").GetInt32();
        var regs = sample.GetProperty("inputRegisters");
        var hardware = Hardware(sample);
        var token = TestContext.Current.CancellationToken;
        return entry switch
        {
            0x2196 => program.Initialize(hardware, cancellationToken: token),
            0x21B8 => program.ResetQueuedRequests(hardware, cancellationToken: token),
            0x21C6 => program.AppendRequest(regs[0].GetByte(), regs[1].GetByte(), hardware, cancellationToken: token),
            0x21EA => program.SelectGameSound(regs[7].GetInt32(), hardware, cancellationToken: token),
            0x2227 => program.EnqueueStop(hardware, cancellationToken: token),
            0x223B => program.EnqueuePause(hardware, cancellationToken: token),
            0x224A => program.EnqueueResume(hardware, cancellationToken: token),
            0x22B2 => program.SwitchDriver((AudioProgram.DriverMode)(regs[0].GetByte() & 128), hardware, cancellationToken: token),
            0x2259 => program.ProcessQueuedRequests(hardware, cancellationToken: token),
            _ => throw new InvalidDataException("Unknown golden wrapper entry")
        };
    }

    private static void EqualSample(JsonElement sample, AudioProgram.OperationResult result, ulong ordinal)
    {
        Assert.Equal(Bytes(sample, "afterHex"), result.State.NativeBytes);
        Assert.Equal(sample.GetProperty("afterBank").GetInt32(), result.State.MappedBank);
        var hardware = sample.GetProperty("hardwareAfter");
        Assert.Equal(new AudioProgram.HardwareInputs(hardware[0].GetByte(), hardware[1].GetByte(), hardware[2].GetByte()), result.Hardware);
        Assert.Equal(Writes(sample), result.Writes.Select(row => (row.InstructionAddress, row.Register, row.Value)));
        Assert.Equal(ordinal + (ulong)result.Writes.Count, result.State.WriteOrdinal);
        var mapped = sample.GetProperty("bank").GetInt32();
        for (var index = 0; index < result.Writes.Count; index++)
        {
            var write = result.Writes[index];
            if (write.Register == 0x2150)
            {
                mapped = write.Value;
            }
            Assert.Equal(ordinal + (ulong)index + 1, write.Ordinal);
            Assert.Equal(mapped, write.MappedBank);
            Assert.Equal(write.InstructionAddress < 0x4000 ? 0 : mapped, write.CodeBank);
            if (write.CodeBank == 0)
            {
                Assert.Equal(-1, write.DriverCallIndex);
            }
            else
            {
                var call = result.DriverCalls[write.DriverCallIndex];
                Assert.True(write.Ordinal > call.Before.WriteOrdinal && write.Ordinal <= call.After.WriteOrdinal);
            }
        }
        var actions = sample.GetProperty("interruptActions").EnumerateArray().Select(row =>
            ((ushort)row.GetProperty("pc").GetInt32(), row.GetProperty("kind").GetString() == "DI"
                ? GbcThps3Bank3DAudioSequencer.InterruptActionKind.Disable : GbcThps3Bank3DAudioSequencer.InterruptActionKind.Enable,
                ordinal + (ulong)row.GetProperty("afterWrites").GetInt32()));
        Assert.Equal(actions, result.InterruptActions.Select(row => (row.InstructionAddress, row.Kind, row.AfterWriteOrdinal)));
        Assert.All(result.InterruptActions, action =>
        {
            Assert.Equal(0x3D, action.CodeBank);
            var call = result.DriverCalls[action.DriverCallIndex];
            Assert.InRange(action.AfterWriteOrdinal, call.Before.WriteOrdinal, call.After.WriteOrdinal);
        });
    }

    private static IEnumerable<(ushort Pc, ushort Address, byte Value)> Writes(JsonElement sample)
    {
        return sample.GetProperty("writes").EnumerateArray()
            .Select(row => ((ushort)row[0].GetInt32(), (ushort)row[1].GetInt32(), row[2].GetByte()));
    }

    private static AudioProgram Restore(GbcThps3AudioCatalog catalog, JsonElement sample, ulong ordinal = 0)
    {
        return AudioProgram.Restore(catalog, Bytes(sample, "beforeHex"), sample.GetProperty("bank").GetInt32(), ordinal);
    }

    private static AudioProgram.HardwareInputs Hardware(JsonElement sample)
    {
        var hardware = sample.GetProperty("hardware");
        return new AudioProgram.HardwareInputs(hardware[0].GetByte(), hardware[1].GetByte(), hardware[2].GetByte());
    }

    private static void EqualState(AudioProgram.Snapshot expected, AudioProgram.Snapshot actual)
    {
        Assert.Equal(expected.RomSha256, actual.RomSha256);
        Assert.Equal(expected.MappedBank, actual.MappedBank);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
    }

    private byte[] NativeInput(byte mode)
    {
        using var golden = Golden();
        return Bytes(golden.RootElement.GetProperty("nativeCases").EnumerateArray()
            .First(row => row.GetProperty("phase").GetString() == "Drain" && Bytes(row, "beforeHex")[114] == mode), "beforeHex");
    }

    private static byte[] Bytes(JsonElement sample, string field) => Convert.FromHexString(sample.GetProperty(field).GetString()!);

    private GbcThps3AudioCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "GBC cartridge not available");
        return GbcThps3AudioCatalog.Load(File.ReadAllBytes(path));
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioProgram.json")));
}
