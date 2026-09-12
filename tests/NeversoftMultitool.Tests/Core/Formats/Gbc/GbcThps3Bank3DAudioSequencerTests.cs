using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Sequencer = NeversoftMultitool.Core.Formats.Gbc.GbcThps3Bank3DAudioSequencer;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3Bank3DAudioSequencerTests(TestPaths paths)
{
    [Fact]
    public void AllNativeSequencePairsMatchFullStateHardwareWritesAndInterruptActions()
    {
        var catalog = Catalog();
        using var golden = Golden();
        Assert.Equal(catalog.RomSha256, golden.RootElement.GetProperty("romSha256").GetString());
        var count = 0;
        var writes = 0;
        foreach (var sample in golden.RootElement.GetProperty("nativeCases").EnumerateArray())
        {
            var sequencer = Sequencer.Restore(catalog, Bytes(sample, "beforeHex"), 100);
            var result = Execute(sequencer, sample, Hardware(sample));
            EqualSample(sample, result);
            count++;
            writes += result.Writes.Count;
        }
        Assert.Equal(246, count);
        Assert.Equal(2193, writes);
        var exclusions = golden.RootElement.GetProperty("excludedNativeParents");
        Assert.Equal(14, exclusions.GetArrayLength());
        Assert.All(exclusions.EnumerateArray(), row =>
        {
            Assert.Equal("Timer", row.GetProperty("phase").GetString());
            Assert.Equal(0x0040, row.GetProperty("vectors")[0].GetInt32());
        });
    }

    [Fact]
    public void AllPrimaryAndSecondarySourceScenariosMatchContinuousStateAndWriteDigests()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var scenarios = 0;
        var calls = 0;
        foreach (var scenario in golden.RootElement.GetProperty("sourceScenarios").EnumerateArray())
        {
            var sequencer = Sequencer.Restore(catalog, Bytes(scenario, "initialHex"));
            var hardware = Hardware(scenario);
            foreach (var call in scenario.GetProperty("calls").EnumerateArray())
            {
                var result = Execute(sequencer, call, hardware);
                Assert.Equal(call.GetProperty("afterSha256").GetString(), Hash(result.State.NativeBytes.ToArray()));
                Assert.Equal(call.GetProperty("writesSha256").GetString(), HashWrites(result.Writes));
                Assert.Equal(call.GetProperty("writes").GetInt32(), result.Writes.Count);
                EqualHardware(call, result.Hardware);
                hardware = result.Hardware;
                calls++;
            }
            scenarios++;
        }
        Assert.Equal(34, scenarios);
        Assert.Equal(4093, calls);
    }

    [Fact]
    public void WarmSelectionsStreamPriorityHardwareAndTimerInitializationMatchOriginalInstructions()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("sourceEdgeCases").EnumerateArray())
        {
            var sequencer = Sequencer.Restore(catalog, Bytes(sample, "beforeHex"), 20);
            var result = Execute(sequencer, sample, Hardware(sample));
            EqualSample(sample, result);
            var expected = sample.GetProperty("streamRequests").EnumerateArray().ToArray();
            Assert.Equal(expected.Length, result.StreamRequests.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                var actual = result.StreamRequests[i];
                Assert.Equal(expected[i].GetProperty("slot").GetInt32(), actual.Slot);
                Assert.Equal(expected[i].GetProperty("previousPriority").GetByte(), actual.PreviousPriority);
                Assert.Equal(expected[i].GetProperty("sourcePriority").GetByte(), actual.SourcePriority);
                Assert.Equal(expected[i].GetProperty("accepted").GetBoolean(), actual.Accepted);
                Assert.Equal(catalog.Streams[actual.Slot].Descriptor, actual.DescriptorSource);
            }
            count++;
        }
        Assert.Equal(493, count);
    }

    [Fact]
    public void ExplicitSharedStreamBoundariesMatchEveryUninterruptedNativeTimerAndPreserveOtherBytes()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("nativeTimerCases").EnumerateArray())
        {
            var sequencer = Sequencer.Restore(catalog, Bytes(sample, "beforeHex"), 1000);
            var boundary = sequencer.CaptureWaveStreamBoundary();
            var stream = GbcThps3WaveStream.Restore(catalog, boundary.StreamState);
            var result = stream.ServiceTimer(sample.GetProperty("interruptedBank").GetInt32(),
                sample.GetProperty("streamingModeEnabled").GetBoolean(), cancellationToken: TestContext.Current.CancellationToken);
            var after = sequencer.ApplyWaveStreamBoundary(boundary, result.State, TestContext.Current.CancellationToken);
            Assert.Equal(Bytes(sample, "afterHex"), after.NativeBytes);
            Assert.Equal(boundary.SequenceState.NativeBytes.Take(103), after.NativeBytes.Take(103));
            Assert.Equal(result.State.WriteOrdinal, after.WriteOrdinal);
            var expectedWrites = sample.GetProperty("writes").EnumerateArray()
                .Select(row => ((ushort)row[0].GetInt32(), (ushort)row[1].GetInt32(), (byte)row[2].GetInt32()));
            Assert.Equal(expectedWrites, result.Writes.Select(row => (row.InstructionAddress, row.Register, row.Value)));
            count++;
        }
        Assert.Equal(1010, count);
    }

    [Fact]
    public void BorrowedStreamBoundaryRejectsStaleOrIncompatibleContextAndCancellationWithoutPartialMerge()
    {
        var catalog = Catalog();
        var sequencer = Sequencer.Restore(catalog, NativeInput(), 30);
        var boundary = sequencer.CaptureWaveStreamBoundary();
        var stream = GbcThps3WaveStream.Restore(catalog, boundary.StreamState);
        var serviced = stream.ServiceTimer(2, true, cancellationToken: TestContext.Current.CancellationToken);
        var before = sequencer.CaptureState();
        Assert.Throws<OperationCanceledException>(() =>
            sequencer.ApplyWaveStreamBoundary(boundary, serviced.State, new CancellationToken(true)));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<InvalidDataException>(() => sequencer.ApplyWaveStreamBoundary(boundary, serviced.State with { RomSha256 = "wrong" }));
        Assert.Throws<InvalidDataException>(() => sequencer.ApplyWaveStreamBoundary(boundary, serviced.State with { NativeBytes = new byte[7] }));
        Assert.Throws<InvalidDataException>(() => sequencer.ApplyWaveStreamBoundary(boundary, serviced.State with { WriteOrdinal = 29 }));
        EqualState(before, sequencer.CaptureState());
        sequencer.InitializeTimer(new(0xBB, 1), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(before.NativeBytes, sequencer.CaptureState().NativeBytes);
        Assert.Equal(before.WriteOrdinal + 3, sequencer.CaptureState().WriteOrdinal);
        Assert.Throws<InvalidDataException>(() => sequencer.ApplyWaveStreamBoundary(boundary, serviced.State));
        var beforeSelection = sequencer.CaptureWaveStreamBoundary();
        sequencer.SelectPrimary(1, new(0xBB, 1), cancellationToken: TestContext.Current.CancellationToken);
        var selected = sequencer.CaptureState();
        Assert.Equal(beforeSelection.SequenceState.WriteOrdinal, selected.WriteOrdinal);
        Assert.False(beforeSelection.SequenceState.NativeBytes.SequenceEqual(selected.NativeBytes));
        Assert.Throws<InvalidDataException>(() => sequencer.ApplyWaveStreamBoundary(beforeSelection, beforeSelection.StreamState));
        EqualState(selected, sequencer.CaptureState());
    }

    [Fact]
    public void BoundsCancellationOrdinalMutablePayloadAndUnknownTargetFailuresRollBackWholeCalls()
    {
        var catalog = Catalog();
        var sequencer = Sequencer.Restore(catalog, NativeInput(), 10);
        var hardware = new Sequencer.HardwareInputs(0xBB, 1);
        var before = sequencer.CaptureState();
        Assert.Throws<InvalidDataException>(() => sequencer.SelectPrimary(1, hardware, new(1)));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<InvalidDataException>(() => sequencer.InitializeTimer(hardware, new(MaxRegisterWrites: 1)));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<OperationCanceledException>(() => sequencer.AdvanceUpdate(hardware, cancellationToken: new CancellationToken(true)));
        EqualState(before, sequencer.CaptureState());
        var exhausted = Sequencer.Restore(catalog, before with { WriteOrdinal = ulong.MaxValue });
        Assert.Throws<InvalidDataException>(() => exhausted.InitializeTimer(hardware));
        EqualState(before with { WriteOrdinal = ulong.MaxValue }, exhausted.CaptureState());
        foreach (var pointer in new[] { 0x8000, 0xC400, 0xFF10 })
        {
            var bytes = NativeInput();
            bytes[0] = 2;
            bytes[0xB] = 2;
            bytes[0xC] = (byte)(pointer & 255);
            bytes[0xD] = (byte)(pointer >> 8);
            var malformed = Sequencer.Restore(catalog, bytes, 10);
            var checkpoint = malformed.CaptureState();
            Assert.Throws<InvalidDataException>(() => malformed.AdvanceUpdate(hardware));
            EqualState(checkpoint, malformed.CaptureState());
        }
        var unownedPointer = new byte[111];
        unownedPointer[0x5F] = 1;
        var cold = Sequencer.Restore(catalog, unownedPointer);
        cold.InitializeTimer(hardware);
        cold.SelectPrimary(0, hardware);
        var retained = cold.CaptureState();
        Assert.Throws<InvalidDataException>(() => cold.AdvanceUpdate(hardware));
        EqualState(retained, cold.CaptureState());
    }

    [Fact]
    public void NativeInputsSnapshotsBorrowedBuffersAndResultCollectionsAreIsolated()
    {
        var catalog = Catalog();
        var bytes = NativeInput();
        var sequencer = Sequencer.Restore(catalog, bytes, 50);
        var snapshot = sequencer.CaptureState();
        Array.Fill(bytes, (byte)255);
        EqualState(snapshot, sequencer.CaptureState());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 0);
        var sourceBytes = snapshot.NativeBytes.ToArray();
        var restored = Sequencer.Restore(catalog, snapshot with { NativeBytes = sourceBytes });
        Array.Fill(sourceBytes, (byte)255);
        EqualState(snapshot, restored.CaptureState());
        var streamSlot = catalog.Streams.First(stream => stream.Priority == 1).Index;
        var result = restored.RequestSecondary(streamSlot, new(0x12, 0xA0)).Operation;
        var writes = result.Writes.ToArray();
        Assert.Throws<NotSupportedException>(() => ((IList<Sequencer.RegisterWrite>)result.Writes).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Sequencer.InterruptAction>)result.InterruptActions).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Sequencer.StreamRequest>)result.StreamRequests).Clear());
        restored.InitializeTimer(new(0x31, 0x02));
        Assert.Equal(writes, result.Writes);
        Assert.Equal(new Sequencer.HardwareInputs(0x56, 0xA4), result.Hardware);
        var boundary = sequencer.CaptureWaveStreamBoundary();
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)boundary.StreamState.NativeBytes)[0] = 0);
        var returned = boundary.StreamState.NativeBytes.ToArray();
        returned[6] ^= 0x5A;
        var after = sequencer.ApplyWaveStreamBoundary(boundary, boundary.StreamState with { NativeBytes = returned });
        Array.Fill(returned, (byte)255);
        EqualState(after, sequencer.CaptureState());
    }

    [Fact]
    public void PublicInputsRejectUnownedSelectorsAndIncompatibleSnapshots()
    {
        var catalog = Catalog();
        var sequencer = Sequencer.Restore(catalog, NativeInput());
        var before = sequencer.CaptureState();
        var hardware = new Sequencer.HardwareInputs(0xBB, 1);
        foreach (var slot in new[] { -1, 32, 255 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.SelectPrimary(slot, hardware));
        }
        foreach (var slot in new[] { -1, 8, 30, 32, 255 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.RequestSecondary(slot, hardware));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.AdvanceUpdate(hardware, new(0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.AdvanceUpdate(hardware, new(MaxRegisterWrites: 65537)));
        Assert.Throws<ArgumentException>(() => Sequencer.Restore(catalog, new byte[110]));
        Assert.Throws<InvalidDataException>(() => Sequencer.Restore(catalog, before with { RomSha256 = "wrong" }));
        Assert.Throws<InvalidDataException>(() => Sequencer.Restore(catalog, before with { NativeBytes = new byte[112] }));
        EqualState(before, sequencer.CaptureState());
    }

    private static Sequencer.OperationResult Execute(Sequencer sequencer, JsonElement sample, Sequencer.HardwareInputs hardware)
    {
        var before = sequencer.CaptureState().WriteOrdinal;
        var entry = sample.GetProperty("entry").GetInt32();
        Sequencer.OperationResult result;
        if (entry == 0x4003)
        {
            var request = sequencer.RequestSecondary(sample.GetProperty("selector").GetInt32(), hardware,
                cancellationToken: TestContext.Current.CancellationToken);
            if (sample.TryGetProperty("accepted", out var accepted))
            {
                Assert.Equal(accepted.GetBoolean(), request.Accepted);
            }
            result = request.Operation;
        }
        else
        {
            result = entry switch
            {
                0x4000 => sequencer.SelectPrimary(sample.GetProperty("selector").GetInt32(), hardware, cancellationToken: TestContext.Current.CancellationToken),
                0x4009 => sequencer.InitializeTimer(hardware, cancellationToken: TestContext.Current.CancellationToken),
                _ => sequencer.AdvanceUpdate(hardware, cancellationToken: TestContext.Current.CancellationToken)
            };
        }
        Assert.Equal(before + (ulong)result.Writes.Count, result.State.WriteOrdinal);
        var phase = entry switch
        {
            0x4000 => Sequencer.WorkPhase.Primary,
            0x4003 => Sequencer.WorkPhase.Secondary,
            0x4009 => Sequencer.WorkPhase.TimerInitialize,
            _ => Sequencer.WorkPhase.Update
        };
        for (var i = 0; i < result.Writes.Count; i++)
        {
            Assert.Equal(before + (ulong)i + 1, result.Writes[i].Ordinal);
            Assert.Equal(phase, result.Writes[i].Phase);
            Assert.Equal(0x3D, result.Writes[i].CodeBank);
            Assert.Equal(0x3D, result.Writes[i].MappedBank);
        }
        return result;
    }

    private static void EqualSample(JsonElement sample, Sequencer.OperationResult result)
    {
        Assert.Equal(Bytes(sample, "afterHex"), result.State.NativeBytes);
        var expected = sample.GetProperty("writes").EnumerateArray()
            .Select(row => ((ushort)row[0].GetInt32(), (ushort)row[1].GetInt32(), (byte)row[2].GetInt32()));
        Assert.Equal(expected, result.Writes.Select(row => (row.InstructionAddress, row.Register, row.Value)));
        EqualHardware(sample, result.Hardware);
        var ordinalBefore = result.State.WriteOrdinal - (ulong)result.Writes.Count;
        var actions = sample.GetProperty("interruptActions").EnumerateArray()
            .Select(row => ((ushort)row.GetProperty("pc").GetInt32(), Enum.Parse<Sequencer.InterruptActionKind>(row.GetProperty("kind").GetString()!),
                ordinalBefore + (ulong)row.GetProperty("afterWrites").GetInt32()));
        Assert.Equal(actions, result.InterruptActions.Select(row => (row.InstructionAddress, row.Kind, row.AfterWriteOrdinal)));
    }

    private static void EqualHardware(JsonElement sample, Sequencer.HardwareInputs hardware)
    {
        Assert.Equal(sample.GetProperty("nr51After").GetByte(), hardware.Nr51);
        Assert.Equal(sample.GetProperty("ieAfter").GetByte(), hardware.InterruptEnable);
    }
    private static void EqualState(Sequencer.Snapshot expected, Sequencer.Snapshot actual)
    {
        Assert.Equal(expected.RomSha256, actual.RomSha256);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
    }
    private static Sequencer.HardwareInputs Hardware(JsonElement sample) => new(sample.GetProperty("nr51").GetByte(), sample.GetProperty("ie").GetByte());
    private static byte[] Bytes(JsonElement sample, string field) => Convert.FromHexString(sample.GetProperty(field).GetString()!);
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static string HashWrites(IReadOnlyList<Sequencer.RegisterWrite> writes)
    {
        var bytes = new byte[writes.Count * 5];
        for (var i = 0; i < writes.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 5), writes[i].InstructionAddress);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 5 + 2), writes[i].Register);
            bytes[i * 5 + 4] = writes[i].Value;
        }
        return Hash(bytes);
    }
    private byte[] NativeInput()
    {
        using var golden = Golden();
        return Bytes(golden.RootElement.GetProperty("nativeCases")[0], "beforeHex");
    }
    private GbcThps3AudioCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "GBC cartridge not available");
        return GbcThps3AudioCatalog.Load(File.ReadAllBytes(path));
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Bank3DAudioSequences.json")));
}
