using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3AudioSequencerTests(TestPaths paths)
{
    [Theory]
    [InlineData("thps3-sequence-natural-03", 501, 6614)]
    [InlineData("thps3-sequence-effect-01", 343, 4502)]
    public void RawNativePairsMatchAllStateBytesAndOrderedInstructionRegisterWrites(string name, int cases, int writes)
    {
        var catalog = Catalog();
        using var golden = Golden();
        Assert.Equal(catalog.RomSha256, golden.RootElement.GetProperty("romSha256").GetString());
        var capture = golden.RootElement.GetProperty("nativeCaptures").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == name);
        var actualCases = 0;
        var actualWrites = 0;
        foreach (var sample in capture.GetProperty("cases").EnumerateArray())
        {
            var sequencer = GbcThps3AudioSequencer.Restore(catalog, Bytes(sample, "beforeHex"));
            var output = Execute(sequencer, sample);
            EqualSample(sample, output.State, output.Writes);
            actualCases++;
            actualWrites += output.Writes.Count;
        }

        Assert.Equal(cases, actualCases);
        Assert.Equal(writes, actualWrites);
    }

    [Fact]
    public void EveryPrimaryAndSecondarySelectionMatchesIndependentContinuousSourceTraces()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var scenarios = 0;
        var calls = 0;
        foreach (var scenario in golden.RootElement.GetProperty("sourceScenarios").EnumerateArray())
        {
            var sequencer = GbcThps3AudioSequencer.Restore(catalog, Bytes(scenario, "initialHex"));
            foreach (var call in scenario.GetProperty("calls").EnumerateArray())
            {
                var output = Execute(sequencer, call);
                Assert.Equal(call.GetProperty("afterSha256").GetString(), Hash(output.State.NativeBytes.ToArray()));
                Assert.Equal(call.GetProperty("writesSha256").GetString(), HashWrites(output.Writes));
                Assert.Equal(call.GetProperty("writes").GetInt32(), output.Writes.Count);
                calls++;
            }

            scenarios++;
        }

        Assert.Equal(39, scenarios);
        Assert.Equal(8630, calls);
    }

    [Fact]
    public void WarmStatePriorityPitchEnvelopeAndFixedRomEdgesMatchOriginalInstructions()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("sourceEdgeCases").EnumerateArray())
        {
            var sequencer = GbcThps3AudioSequencer.Restore(catalog, Bytes(sample, "beforeHex"));
            var output = Execute(sequencer, sample);
            EqualSample(sample, output.State, output.Writes);
            count++;
        }

        Assert.Equal(522, count);
    }

    [Fact]
    public void ColdAndWarmInitializationPreserveDistinctNativeContext()
    {
        var catalog = Catalog();
        var cold = GbcThps3AudioSequencer.CreateCold(catalog);
        Assert.Equal(27, cold.InitialRegisterWrites.Count);
        Assert.All(cold.InitialRegisterWrites,
            write => Assert.Equal(GbcThps3AudioSequencer.WorkPhase.Initialize, write.Phase));
        Assert.Equal(new byte[] { 0, 0 }, cold.CaptureState().NativeBytes.Skip(109));
        var warm = GbcThps3AudioSequencer.Restore(catalog, Enumerable.Repeat((byte)0xA5, 111).ToArray(), 100);
        var initialized = warm.InvokeNativeInitialize(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0xA5, 0xA5 }, initialized.State.NativeBytes.Skip(109));
        Assert.Equal((byte)0xA5, initialized.State.NativeBytes[0x60]);
        Assert.Equal((byte)0xA5, initialized.State.NativeBytes[0x61]);
        Assert.Equal((ulong)101, initialized.Writes[0].Ordinal);
        Assert.All(initialized.Writes, write => Assert.Equal(GbcThps3AudioSequencer.WorkPhase.Initialize, write.Phase));
        var selected = warm.SelectPrimary(1, cancellationToken: TestContext.Current.CancellationToken);
        Assert.All(selected.Writes, write => Assert.Equal(GbcThps3AudioSequencer.WorkPhase.Primary, write.Phase));
    }

    [Fact]
    public void PriorityRejectionPreservesEveryByteAndAcceptsEqualPriorityRepeats()
    {
        var catalog = Catalog();
        var state = GbcThps3AudioSequencer.CreateCold(catalog).CaptureState().NativeBytes.ToArray();
        state[0x5F] = 0x17;
        state[0x60] = 0xC4;
        state[0x66] = 127;
        var sequencer = GbcThps3AudioSequencer.Restore(catalog, state, 80);
        var before = sequencer.CaptureState();
        Assert.False(sequencer.RequestSecondary(1, cancellationToken: TestContext.Current.CancellationToken).Accepted); // Source requested priority100 is gated by127.
        EqualState(before, sequencer.CaptureState());
        Assert.True(sequencer.RequestSecondary(0, cancellationToken: TestContext.Current.CancellationToken).Accepted); // Equal127: wrapping127-1-127 has sign bit set.
        Assert.True(sequencer.RequestSecondary(0, cancellationToken: TestContext.Current.CancellationToken).Accepted);
        Assert.Equal((ulong)80, sequencer.CaptureState().WriteOrdinal); // Requests emit no APU writes.
    }

    [Fact]
    public void BoundsCancellationOrdinalAndMutablePayloadFailuresRollbackTheWholeOperation()
    {
        var catalog = Catalog();
        var sequencer = GbcThps3AudioSequencer.CreateCold(catalog);
        var before = sequencer.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            sequencer.SelectPrimary(1, new GbcThps3AudioSequencer.ExecutionBounds(1), TestContext.Current.CancellationToken));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<InvalidDataException>(() =>
            sequencer.SelectPrimary(1, new GbcThps3AudioSequencer.ExecutionBounds(MaxRegisterWrites: 1), TestContext.Current.CancellationToken));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<OperationCanceledException>(() =>
            sequencer.AdvanceUpdate(cancellationToken: new CancellationToken(true)));
        EqualState(before, sequencer.CaptureState());
        var exhausted = GbcThps3AudioSequencer.Restore(catalog, before with { WriteOrdinal = ulong.MaxValue });
        Assert.Throws<InvalidDataException>(() => exhausted.InvokeNativeInitialize(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(ulong.MaxValue, exhausted.CaptureState().WriteOrdinal);
        Assert.Equal(before.NativeBytes, exhausted.CaptureState().NativeBytes);
        sequencer.SelectPrimary(1, cancellationToken: TestContext.Current.CancellationToken);
        sequencer.AdvanceUpdate(cancellationToken: TestContext.Current.CancellationToken);
        foreach (var pointer in new[] { 0x8000, 0xC40A, 0xFF10 })
        {
            var state = sequencer.CaptureState().NativeBytes.ToArray();
            state[0] = 2;
            state[0xB] = 2;
            state[0xC] = (byte)(pointer & 255);
            state[0xD] = (byte)(pointer >> 8);
            var malformed = GbcThps3AudioSequencer.Restore(catalog, state, 19);
            var checkpoint = malformed.CaptureState();
            Assert.Throws<InvalidDataException>(() => malformed.AdvanceUpdate(cancellationToken: TestContext.Current.CancellationToken));
            EqualState(checkpoint, malformed.CaptureState());
        }
    }

    [Fact]
    public void InputsSnapshotsAndEarlierWriteCollectionsCannotMutateTheDriver()
    {
        var catalog = Catalog();
        var bytes = GbcThps3AudioSequencer.CreateCold(catalog).CaptureState().NativeBytes.ToArray();
        var sequencer = GbcThps3AudioSequencer.Restore(catalog, bytes);
        var snapshot = sequencer.CaptureState();
        Array.Fill(bytes, (byte)255);
        EqualState(snapshot, sequencer.CaptureState());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 0);
        var writes = sequencer.SelectPrimary(1, cancellationToken: TestContext.Current.CancellationToken).Writes;
        var retained = writes.ToArray();
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps3AudioSequencer.RegisterWrite>)writes).Clear());
        sequencer.AdvanceUpdate(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(retained, writes);
        var mutable = snapshot.NativeBytes.ToArray();
        var restored = GbcThps3AudioSequencer.Restore(catalog, snapshot with { NativeBytes = mutable });
        mutable[0] ^= 255;
        EqualState(snapshot, restored.CaptureState());
    }

    [Fact]
    public void PublicSelectorsSnapshotsAndBoundsRejectInvalidInputs()
    {
        var catalog = Catalog();
        var sequencer = GbcThps3AudioSequencer.CreateCold(catalog);
        var before = sequencer.CaptureState();
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.SelectPrimary(-1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.SelectPrimary(7, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.RequestSecondary(32, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            sequencer.AdvanceUpdate(new GbcThps3AudioSequencer.ExecutionBounds(0), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            sequencer.AdvanceUpdate(new GbcThps3AudioSequencer.ExecutionBounds(MaxRegisterWrites: 65537), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => GbcThps3AudioSequencer.Restore(catalog, new byte[110]));
        Assert.Throws<InvalidDataException>(() =>
            GbcThps3AudioSequencer.Restore(catalog, before with { RomSha256 = "wrong" }));
        EqualState(before, sequencer.CaptureState());
    }

    private static (GbcThps3AudioSequencer.Snapshot State, IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> Writes)
        Execute(GbcThps3AudioSequencer sequencer, JsonElement sample)
    {
        var before = sequencer.CaptureState().WriteOrdinal;
        var entry = sample.GetProperty("entry").GetInt32();
        GbcThps3AudioSequencer.Snapshot state;
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> writes;
        if (entry == 0x4003)
        {
            var request = sequencer.RequestSecondary(sample.GetProperty("selector").GetInt32());
            Assert.Equal(sample.GetProperty("accepted").GetBoolean(), request.Accepted);
            state = request.State;
            writes = request.Writes;
        }
        else
        {
            var operation = entry == 0x4000
                ? sequencer.SelectPrimary(sample.GetProperty("selector").GetInt32())
                : sequencer.AdvanceUpdate();
            state = operation.State;
            writes = operation.Writes;
        }

        Assert.Equal(before + (ulong)writes.Count, state.WriteOrdinal);
        var phase = entry switch
        {
            0x4000 => GbcThps3AudioSequencer.WorkPhase.Primary,
            0x4003 => GbcThps3AudioSequencer.WorkPhase.Secondary,
            _ => GbcThps3AudioSequencer.WorkPhase.Update
        };
        for (var i = 0; i < writes.Count; i++)
        {
            Assert.Equal(before + (ulong)i + 1, writes[i].Ordinal);
            Assert.Equal(phase, writes[i].Phase);
            Assert.Equal(63, writes[i].CodeBank);
            Assert.Equal(63, writes[i].MappedBank);
        }

        return (state, writes);
    }

    private static void EqualSample(JsonElement sample, GbcThps3AudioSequencer.Snapshot state,
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> writes)
    {
        Assert.Equal(Bytes(sample, "afterHex"), state.NativeBytes);
        var expected = sample.GetProperty("writes").EnumerateArray()
            .Select(row => ((ushort)row[0].GetInt32(), (ushort)row[1].GetInt32(), (byte)row[2].GetInt32()));
        Assert.Equal(expected, writes.Select(row => (row.InstructionAddress, row.Register, row.Value)));
    }

    private static void EqualState(GbcThps3AudioSequencer.Snapshot expected, GbcThps3AudioSequencer.Snapshot actual)
    {
        Assert.Equal(expected.RomSha256, actual.RomSha256);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
    }

    private GbcThps3AudioCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "GBC cartridge not available");
        return GbcThps3AudioCatalog.Load(File.ReadAllBytes(path));
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioSequences.json")));
    }

    private static byte[] Bytes(JsonElement value, string field)
    {
        return Convert.FromHexString(value.GetProperty(field).GetString()!);
    }

    private static string Hash(byte[] value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(value));
    }

    private static string HashWrites(IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> writes)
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
}