using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using AudioProgram = NeversoftMultitool.Core.Formats.Gbc.GbcThps3AudioProgram;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3AudioTimerTests(TestPaths paths)
{
    [Fact]
    public void AllRetainedNativeTimersMatchFullStateAndBusWithDeclaredEntryMapping()
    {
        var catalog = Catalog();
        using var golden = Golden();
        Assert.Contains("not independently native-captured", golden.RootElement.GetProperty("nativeMappingPolicy").GetString());
        var calls = 0;
        var writes = 0;
        var reads = 0;
        foreach (var sample in golden.RootElement.GetProperty("cases").EnumerateArray()
                     .Where(row => row.GetProperty("kind").GetString() == "native"))
        {
            var result = Invoke(Restore(catalog, sample), sample.GetProperty("request"));
            EqualExpected(sample.GetProperty("expected"), result);
            writes += result.Writes.Count;
            reads += result.Timer!.StatReads.Count;
            calls++;
        }
        Assert.Equal(1413, calls);
        Assert.Equal(13178, writes);
        Assert.Equal(21216, reads);
    }

    [Fact]
    public void SourceCasesPreserveLiteralModeDistinctMappingAndExplicitPolling()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("cases").EnumerateArray()
                     .Where(row => row.GetProperty("kind").GetString() == "source"))
        {
            var result = Invoke(Restore(catalog, sample), sample.GetProperty("request"));
            EqualExpected(sample.GetProperty("expected"), result);
            Assert.Equal(result.Writes.Count == 0 ? 0 : 16, result.SourceReads);
            if (sample.GetProperty("name").GetString() == "maximum-final-bus-ordinal")
            {
                Assert.Equal(ulong.MaxValue, result.State.WriteOrdinal);
            }
            count++;
        }
        Assert.Equal(25, count);
    }

    [Fact]
    public void ContinuousStartupTimerAndLaterDriverActionsShareOneGlobalBusOrdinal()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sequence = golden.RootElement.GetProperty("continuousProgram");
        var program = Restore(catalog, sequence);
        var requests = sequence.GetProperty("operations");
        var expected = sequence.GetProperty("expected");
        var cartridgeWrites = 0;
        for (var index = 0; index < requests.GetArrayLength(); index++)
        {
            var result = Invoke(program, requests[index]);
            EqualExpected(expected[index], result);
            cartridgeWrites += result.CartridgeControlWrites.Count;
            if (index == 3)
            {
                Assert.Equal(27, result.Writes.Count);
                var action = Assert.Single(result.InterruptActions);
                Assert.Equal(-1, action.DriverCallIndex);
                Assert.Equal(236ul, action.AfterWriteOrdinal);
                Assert.Equal(263ul, result.State.WriteOrdinal);
            }
            if (index == 5)
            {
                Assert.Equal(2, result.InterruptActions.Count);
                Assert.All(result.InterruptActions, action => Assert.Equal(271ul, action.AfterWriteOrdinal));
            }
        }
        Assert.Equal(3, cartridgeWrites);
        Assert.Equal(281ul, program.CaptureState().WriteOrdinal);
    }

    [Fact]
    public void LatePollingSourceWriteAndOrdinalFailuresRollBackTheWholeTimer()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sample = SourceCase(golden, "stream-0-block-0");
        var program = Restore(catalog, sample);
        var before = program.CaptureState();
        var hardware = Hardware(sample.GetProperty("request"));
        var shadow = sample.GetProperty("request").GetProperty("bankShadow").GetByte();
        foreach (var values in new byte[][] { [], [1], new byte[257], [0, 0], [3, 2], [1, 0, 1] })
        {
            Assert.Throws<InvalidDataException>(() => program.ServiceTimer(shadow, values, hardware));
            EqualState(before, program.CaptureState());
        }
        foreach (var bounds in new[]
                 {
                     new AudioProgram.TimerExecutionBounds(MaxSourceReads: 15),
                     new AudioProgram.TimerExecutionBounds(MaxHardwareWrites: 27),
                     new AudioProgram.TimerExecutionBounds(MaxStatReads: 3)
                 })
        {
            Assert.Throws<InvalidDataException>(() => program.ServiceTimer(shadow, [0, 3, 2, 1], hardware, bounds));
            EqualState(before, program.CaptureState());
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => program.ServiceTimer(shadow, [1, 0], hardware,
            new(MaxStatReads: 257)));
        Assert.Throws<OperationCanceledException>(() => program.ServiceTimer(shadow, [1, 0], hardware,
            cancellationToken: new CancellationToken(true)));
        EqualState(before, program.CaptureState());
        var overflow = AudioProgram.Restore(catalog, before with { WriteOrdinal = ulong.MaxValue - 27 });
        var overflowBefore = overflow.CaptureState();
        Assert.Throws<InvalidDataException>(() => overflow.ServiceTimer(shadow, [1, 0], hardware));
        EqualState(overflowBefore, overflow.CaptureState());
        EqualExpected(sample.GetProperty("expected"), Invoke(program, sample.GetProperty("request")));
    }

    [Fact]
    public void OnlyActivePathsValidateRestorationShadowAndPendingSource()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sample = SourceCase(golden, "stream-0-block-0");
        var initial = Bytes(sample, "initialStateHex");
        var hardware = Hardware(sample.GetProperty("request"));
        foreach (var change in new[] { (Offset: 0x6A, Value: (byte)1), (Offset: 0x6B, Value: (byte)0xEF), (Offset: 0x67, Value: (byte)2) })
        {
            var bytes = (byte[])initial.Clone();
            bytes[change.Offset] = change.Value;
            var program = AudioProgram.Restore(catalog, bytes, 2, 17);
            Assert.Throws<InvalidDataException>(() => program.ServiceTimer(3, [1, 0], hardware));
            Assert.Equal(bytes, program.CaptureState().NativeBytes);
            Assert.Equal(17ul, program.CaptureState().WriteOrdinal);
        }
        var active = AudioProgram.Restore(catalog, initial, 2, 17);
        Assert.Throws<InvalidDataException>(() => active.ServiceTimer(255, [1, 0], hardware));
        foreach (var disabled in new[] { false, true })
        {
            var bytes = (byte[])initial.Clone();
            bytes[0x6A] = 255;
            bytes[0x6B] = 1;
            bytes[0x6C] = 0;
            if (disabled)
            {
                bytes[114] = 0;
                bytes[0x67] = 255;
                bytes[0x68] = 255;
            }
            else
            {
                bytes[0x67] = 0;
                bytes[0x68] = 0;
            }
            var program = AudioProgram.Restore(catalog, bytes, 2, 17);
            Assert.Throws<InvalidDataException>(() => program.ServiceTimer(255, [3, 2], hardware));
            var result = program.ServiceTimer(255, [0, 3, 2, 1], hardware);
            Assert.Equal(bytes, result.State.NativeBytes);
            Assert.Equal((2, 17ul), (result.State.MappedBank, result.State.WriteOrdinal));
            Assert.Equal(hardware, result.Hardware);
            Assert.Empty(result.Writes);
            Assert.Empty(result.InterruptActions);
            Assert.Equal(0, result.SourceReads);
            Assert.Equal(255, result.Timer!.BankShadow);
            Assert.Equal(4, result.Timer.StatReads.Count);
            Assert.Null(result.Timer.SourceBlock);
        }
    }

    [Fact]
    public void TimerResultsAreImmutableAndInvalidateOlderStreamBoundaries()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sample = SourceCase(golden, "stream-0-block-0");
        var program = Restore(catalog, sample);
        var boundary = program.CaptureWaveStreamBoundary();
        var reads = new byte[] { 0, 3, 2, 1 };
        var result = program.ServiceTimer(7, reads, Hardware(sample.GetProperty("request")));
        reads[0] = 255;
        Assert.Equal(0, result.Timer!.StatReads[0].Value);
        Assert.Throws<NotSupportedException>(() => ((IList<AudioProgram.TimerStatRead>)result.Timer.StatReads).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<AudioProgram.RegisterWrite>)result.Writes).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)result.State.NativeBytes).Clear());
        Assert.Throws<InvalidDataException>(() => program.ApplyWaveStreamBoundary(boundary, boundary.StreamState));
        var retained = result.State.NativeBytes.ToArray();
        var next = program.ResetQueuedRequests(new(1, 2, 3));
        Assert.Null(next.Timer);
        Assert.Equal(retained, result.State.NativeBytes);
    }

    internal static void EqualExpected(JsonElement expected, AudioProgram.OperationResult result)
    {
        var after = expected.GetProperty("after");
        Assert.Equal(Bytes(after, "hex"), result.State.NativeBytes);
        Assert.Equal(after.GetProperty("mappedBank").GetInt32(), result.State.MappedBank);
        Assert.Equal(after.GetProperty("writeOrdinal").GetUInt64(), result.State.WriteOrdinal);
        Assert.Equal(Hardware(expected, "hardwareAfter"), result.Hardware);
        Assert.Equal(expected.GetProperty("writes").EnumerateArray().Select(row =>
                (row.GetProperty("ordinal").GetUInt64(), row.GetProperty("phase").GetString()!, row.GetProperty("codeBank").GetInt32(),
                    row.GetProperty("mappedBank").GetInt32(), row.GetProperty("instructionAddress").GetInt32(),
                    row.GetProperty("register").GetInt32(), row.GetProperty("value").GetInt32(), row.GetProperty("driverCallIndex").GetInt32())),
            result.Writes.Select(row => (row.Ordinal, row.Phase.ToString(), row.CodeBank, row.MappedBank,
                (int)row.InstructionAddress, (int)row.Register, (int)row.Value, row.DriverCallIndex)));
        Assert.Equal(expected.GetProperty("cartridgeControlWrites").EnumerateArray().Select(row =>
                (row.GetProperty("ordinal").GetUInt64(), row.GetProperty("instructionAddress").GetInt32(),
                    row.GetProperty("address").GetInt32(), row.GetProperty("value").GetInt32())),
            result.CartridgeControlWrites.Select(row => (row.Ordinal, (int)row.InstructionAddress, (int)row.Address, (int)row.Value)));
        Assert.Equal(expected.GetProperty("interruptActions").EnumerateArray().Select(row =>
                (row.GetProperty("driverCallIndex").GetInt32(), row.GetProperty("codeBank").GetInt32(),
                    row.GetProperty("instructionAddress").GetInt32(), row.GetProperty("kind").GetString()!,
                    row.GetProperty("afterWriteOrdinal").GetUInt64())),
            result.InterruptActions.Select(row => (row.DriverCallIndex, row.CodeBank, (int)row.InstructionAddress,
                row.Kind.ToString(), row.AfterWriteOrdinal)));
        if (!expected.TryGetProperty("timer", out var timer))
        {
            Assert.Null(result.Timer);
            return;
        }
        var actual = Assert.IsType<AudioProgram.TimerDetails>(result.Timer);
        Assert.Equal(timer.GetProperty("disposition").GetString(), actual.Disposition.ToString());
        Assert.Equal(timer.GetProperty("bankShadow").GetByte(), actual.BankShadow);
        Assert.Empty(result.DriverCalls);
        Assert.Equal(timer.GetProperty("statReads").EnumerateArray().Select(row =>
                (row.GetProperty("index").GetInt32(), row.GetProperty("instructionAddress").GetInt32(),
                    row.GetProperty("register").GetInt32(), row.GetProperty("value").GetInt32(), row.GetProperty("afterWriteOrdinal").GetUInt64())),
            actual.StatReads.Select(row => (row.Index, (int)row.InstructionAddress, (int)row.Register, (int)row.Value, row.AfterWriteOrdinal)));
        var returnBoundary = timer.GetProperty("sourceReturn");
        Assert.Equal((returnBoundary.GetProperty("codeBank").GetInt32(), returnBoundary.GetProperty("instructionAddress").GetInt32(),
                returnBoundary.GetProperty("opcode").GetInt32(), returnBoundary.GetProperty("afterWriteOrdinal").GetUInt64()),
            (actual.SourceReturn.CodeBank, (int)actual.SourceReturn.InstructionAddress, (int)actual.SourceReturn.Opcode,
                actual.SourceReturn.AfterWriteOrdinal));
        var sourceBlock = timer.GetProperty("sourceBlock");
        if (sourceBlock.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual.SourceBlock);
        }
        else
        {
            var block = Assert.IsType<GbcThps3AudioCatalog.SourceBlock>(actual.SourceBlock);
            Assert.Equal(sourceBlock.GetProperty("streamIndex").GetInt32(), block.StreamIndex);
            Assert.Equal(sourceBlock.GetProperty("blockIndex").GetInt32(), block.BlockIndex);
            var source = sourceBlock.GetProperty("source");
            Assert.Equal((source.GetProperty("bank").GetInt32(), source.GetProperty("address").GetInt32(),
                    source.GetProperty("romOffset").GetInt32(), source.GetProperty("bytes").GetInt32(), source.GetProperty("sha256").GetString()!),
                (block.Source.Bank, block.Source.Address, block.Source.RomOffset, block.Source.Bytes, block.Source.Sha256));
        }
    }

    internal static AudioProgram.OperationResult Invoke(AudioProgram program, JsonElement request)
    {
        var hardware = Hardware(request);
        return request.GetProperty("operation").GetString() switch
        {
            "timer" => program.ServiceTimer(request.GetProperty("bankShadow").GetByte(),
                request.GetProperty("statReadValues").EnumerateArray().Select(value => value.GetByte()).ToArray(), hardware),
            "append" => program.AppendRequest(request.GetProperty("command").GetByte(), request.GetProperty("value").GetByte(), hardware),
            "drain" => program.ProcessQueuedRequests(hardware),
            _ => throw new InvalidDataException("Unexpected timer fixture operation")
        };
    }

    private static void EqualState(AudioProgram.Snapshot expected, AudioProgram.Snapshot actual)
    {
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
        Assert.Equal(expected.MappedBank, actual.MappedBank);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
    }
    private static JsonElement SourceCase(JsonDocument golden, string name) => golden.RootElement.GetProperty("cases")
        .EnumerateArray().Single(row => row.GetProperty("name").GetString() == name);
    private static byte[] Bytes(JsonElement row, string field) => Convert.FromHexString(row.GetProperty(field).GetString()!);
    private static AudioProgram Restore(GbcThps3AudioCatalog catalog, JsonElement row) => AudioProgram.Restore(catalog,
        Bytes(row, "initialStateHex"), row.GetProperty("mappedBank").GetInt32(), row.GetProperty("writeOrdinal").GetUInt64());
    private static AudioProgram.HardwareInputs Hardware(JsonElement row, string field = "hardware")
    {
        var hw = row.GetProperty(field);
        return new(hw.GetProperty("nr51").GetByte(), hw.GetProperty("interruptEnable").GetByte(), hw.GetProperty("interruptFlags").GetByte());
    }
    private GbcThps3AudioCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "GBC cartridge unavailable");
        return GbcThps3AudioCatalog.Load(File.ReadAllBytes(path));
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioTimer.json")));
}
