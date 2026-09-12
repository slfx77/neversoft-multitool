using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using FrameSequencer = NeversoftMultitool.Core.Formats.Gbc.GbcThps2FrameProgramSequencer;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps2SpriteArtService;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2FrameProgramTests(TestPaths paths)
{
    [Fact]
    public void AllEightProgramsRetainSourceRecordsAndIgnoredTerminatorLookahead()
    {
        var rom = Rom();
        var catalog = GbcThps2FrameProgramCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden("GbcThps2FramePrograms.json");
        Assert.Equal(8, catalog.Programs.Count);
        Assert.Equal(rom.AsSpan(0x10000, 16).ToArray(), catalog.ReadSource(catalog.RootTable));
        var count = 0;
        foreach (var program in catalog.Programs)
        {
            var expected = golden.RootElement.GetProperty("programs")[program.Index];
            Assert.Equal(expected.GetProperty("root").GetUInt16(), program.Address);
            Assert.Equal(Bytes(expected, "sourceHex"), catalog.ReadSource(program.Source));
            Assert.Equal(254, program.Records[^1].Duration);
            for (var index = 0; index < program.Records.Count; index++)
            {
                var record = program.Records[index];
                var reference = expected.GetProperty("records")[index];
                Assert.Equal(reference.GetProperty("offset").GetByte(), record.Offset);
                Assert.Equal(reference.GetProperty("duration").GetByte(), record.Duration);
                Assert.Equal(reference.GetProperty("value").GetByte(), record.Value);
                Assert.Equal(Bytes(reference, "readHex"), catalog.ReadSource(record.Source));
                Assert.Equal(Hash(catalog.ReadSource(record.Source)), record.Source.Sha256);
                count++;
            }
        }

        Assert.Equal(24, count);
        Assert.Equal(0x21, catalog.Programs[^1].Records[^1].Value); // First byte of following code, read but ignored.
        Assert.Equal(rom.AsSpan(0x2AA6, 0x2B32 - 0x2AA6).ToArray(), catalog.ReadSource(catalog.Dispatcher));
        Assert.Equal(rom.AsSpan(0x275F, 15).ToArray(), catalog.ReadSource(catalog.Wrapper));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.RootTable with { Address = 0x4002 }));
        var copy = catalog.ReadSource(catalog.RootTable);
        Array.Fill(copy, (byte)0);
        Assert.Equal(0x10, catalog.ReadSource(catalog.RootTable)[0]);
        rom[0x10000] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps2FrameProgramCatalog.Load(rom));
        Assert.Throws<OperationCanceledException>(() => GbcThps2FrameProgramCatalog.Load(rom, new(true)));
    }

    [Fact]
    public void All3072SourceAnd480NativeCallsMatchObjectRequestsAndVisitedRecords()
    {
        var catalog = GbcThps2FrameProgramCatalog.Load(Rom());
        using var golden = Golden("GbcThps2FramePrograms.json");
        Assert.Equal(GbcThps2FrameProgramCatalog.SupportedSha256, golden.RootElement.GetProperty("romSha256").GetString());
        Assert.Equal(166418, golden.RootElement.GetProperty("originalInstructions").GetInt32());
        foreach (var property in new[] { "sourceCases", "nativeCases" })
        {
            var count = 0;
            foreach (var row in golden.RootElement.GetProperty(property).EnumerateArray())
            {
                var before = Bytes(row, "beforeHex");
                var sequencer = FrameSequencer.Restore(catalog, before, 19);
                var result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
                Assert.Equal(Bytes(row, "afterHex"), result.State.NativeBytes);
                Assert.Equal(19UL + (ulong)result.Commands.Count, result.State.CommandOrdinal);
                Assert.Equal(Enumerable.Range(0, result.Commands.Count).Select(index => 19UL + (ulong)index),
                    result.Commands.Select(value => value.Ordinal));
                Assert.Equal(row.GetProperty("visits").EnumerateArray().Select(value =>
                    (value.GetProperty("address").GetInt32(), value.GetProperty("duration").GetByte(), value.GetProperty("value").GetByte())),
                    result.Commands.Select(value => ((int)value.Record.Source.Address, value.Record.Duration, value.Record.Value)));
                Assert.Equal(result.Commands.Count * 2 + (before[28] == 1 ? 2 : 0), result.SourceBytes);
                count++;
            }

            Assert.Equal(property == "sourceCases" ? 3072 : 480, count);
        }
    }

    [Fact]
    public void AllSourceCallsComposeWithCompleteArtworkStateAndIndependentBankInputs()
    {
        var rom = Rom();
        var catalog = GbcThps2FrameProgramCatalog.Load(rom);
        var artCatalog = GbcThps2SpriteCatalog.Load(rom);
        using var fixture = Golden("GbcThps2FramePrograms.json");
        using var art = Golden("GbcThps2SpriteArtService.json");
        var template = Bytes(art.RootElement, "controlTemplateHex");
        var output = Enumerable.Range(0, 512).Select(index => (byte)(index * 31 + 7)).ToArray();
        var history = Enumerable.Range(0, 2048).Select(index => (byte)(index * 19 + 3)).ToArray();
        var service = Art.Restore(artCatalog, template, output, history);
        foreach (var row in fixture.RootElement.GetProperty("sourceCases").EnumerateArray())
        {
            var control = (byte[])template.Clone();
            Merge(control, Bytes(row, "beforeHex"));
            control[108] = row.GetProperty("inputBankShadow").GetByte();
            control[113] = row.GetProperty("inputRomBank").GetByte();
            var expected = (byte[])control.Clone();
            Merge(expected, Bytes(row, "afterHex"));
            expected[108] = expected[113] = 4;
            service.RestoreNativeState(control, output, history, 7);
            var result = service.AdvanceFrameProgramCall(catalog, token: TestContext.Current.CancellationToken);
            Assert.Equal(expected, result.State.NativeControl);
            Assert.Equal(output, result.State.Output);
            Assert.Equal(history, result.State.History);
            Assert.Equal(8UL, result.State.OperationOrdinal);
            Assert.Equal((ulong)result.Program.Commands.Count, result.Program.State.CommandOrdinal);
        }
    }

    [Fact]
    public void FrameRequestsPreserveOldPreparedArtAndSeparateProgramAndScriptHistories()
    {
        var rom = Rom();
        var programs = GbcThps2FrameProgramCatalog.Load(rom);
        var catalog = GbcThps2SpriteCatalog.Load(rom);
        using var golden = Golden("GbcThps2SpriteArtService.json");
        var service = Art.Restore(catalog, Bytes(golden.RootElement, "controlTemplateHex"), new byte[512], new byte[2048]);
        service.RequestArt(0, 0);
        service.ServiceArt();
        service.PrepareTransfer();
        var state = service.CaptureState().CopyScriptContract();
        state[27] = 2;
        state[28] = 1;
        state[33] = 1;
        state[18] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(19, 2), 0x4E3A);
        state[21] = 0;
        service.ApplyScriptState(state);
        var before = service.CaptureState();
        var frame = service.AdvanceFrameProgramCall(programs);
        Assert.Equal(1, frame.State.RequestedFrame);
        Assert.Equal(0, frame.State.AppliedFrame);
        Assert.Equal(1UL, frame.Program.State.CommandOrdinal);
        Assert.Equal(before.PreparedOwnership, frame.State.PreparedOwnership);
        Assert.Equal(before.Output, frame.State.Output);
        Assert.Equal(before.History, frame.State.History);
        var restored = Art.Restore(catalog, frame.State);
        var script = service.AdvanceScriptCall();
        Assert.Equal(2UL, script.Script.State.CommandOrdinal);
        Assert.Equal(1UL, service.AdvanceFrameProgramCall(programs).Program.State.CommandOrdinal); // countdown only
        Assert.Equal(1UL, restored.AdvanceFrameProgramCall(programs).Program.State.CommandOrdinal);
        var transfer = Assert.Single(service.SubmitTransfer().Transfers);
        Assert.Equal(0, Assert.Single(transfer.SourceOwnership.Aliases).FrameIndex);
        Assert.Equal(catalog.Contexts[0].Frames[0].Art.DecodedSha256, transfer.Sha256);

        var native = restored.CaptureState();
        var control = native.CopyNativeControl();
        control[29] = 1;
        restored.RestoreNativeState(control, native.CopyOutput(), native.CopyHistory());
        var next = restored.AdvanceFrameProgramCall(programs);
        Assert.Equal(1UL, next.Program.State.CommandOrdinal);
        Assert.Equal(1, next.State.RequestedFrame); // Pending request stalls art only; the frame-program record is consumed.
        Assert.Equal("artBusy", next.Program.Outcome);
        Assert.Empty(next.State.PreparedOwnership.Aliases);
    }

    [Fact]
    public void LoopBudgetPointerPhaseCancellationAndOrdinalFailuresPreserveBothViews()
    {
        var rom = Rom();
        var catalog = GbcThps2FrameProgramCatalog.Load(rom);
        var state = new byte[43];
        state[28] = 2;
        state[29] = 1;
        state[32] = 4;
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(30, 2), 0x4010);
        var sequencer = FrameSequencer.Restore(catalog, state, 17);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(new(MaxCommands: 1)));
        Assert.Equal(state, sequencer.CaptureState().NativeBytes);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(new(MaxSourceRecordBytes: 3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.AdvanceCall(new(MaxCommands: 0)));
        Assert.Throws<OperationCanceledException>(() => sequencer.AdvanceCall(token: new(true)));
        Assert.Equal(state, sequencer.CaptureState().NativeBytes);
        Assert.Equal(17UL, sequencer.CaptureState().CommandOrdinal);
        var resumed = sequencer.AdvanceCall();
        Assert.Equal(19UL, resumed.State.CommandOrdinal);
        Assert.Equal(2, resumed.Commands.Count);
        Assert.Equal("loop", resumed.Commands[0].Outcome);
        Assert.Equal("frameSet", resumed.Commands[1].Outcome);
        Assert.Throws<OverflowException>(() => FrameSequencer.Restore(catalog, state, ulong.MaxValue).AdvanceCall());

        foreach (var (offset, value) in new (int, byte)[] { (28, 0), (28, 3), (30, 0), (32, 1) })
        {
            var invalid = (byte[])state.Clone();
            invalid[offset] = value;
            var candidate = FrameSequencer.Restore(catalog, invalid);
            Assert.Throws<InvalidDataException>(() => candidate.AdvanceCall());
            Assert.Equal(invalid, candidate.CaptureState().NativeBytes);
        }

        using var art = Golden("GbcThps2SpriteArtService.json");
        var control = Bytes(art.RootElement, "controlTemplateHex");
        Merge(control, state);
        var service = Art.Restore(GbcThps2SpriteCatalog.Load(rom), control, new byte[512], new byte[2048]);
        var before = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.AdvanceFrameProgramCall(catalog, new(MaxCommands: 1)));
        Assert.Equal(before.NativeControl, service.CaptureState().NativeControl);
        Assert.Equal(before.OperationOrdinal, service.CaptureState().OperationOrdinal);
        Assert.Equal(before.PreparedOwnership, service.CaptureState().PreparedOwnership);
        service.RestoreNativeState(control, new byte[512], new byte[2048], ulong.MaxValue);
        Assert.Throws<OverflowException>(() => service.AdvanceFrameProgramCall(catalog));
        Assert.Equal(control, service.CaptureState().NativeControl);
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden(string file)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, file)));
    }

    private static byte[] Bytes(JsonElement row, string property)
    {
        return Convert.FromHexString(row.GetProperty(property).GetString()!);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void Merge(byte[] control, byte[] contract)
    {
        contract.AsSpan(0, 39).CopyTo(control);
        contract.AsSpan(39, 3).CopyTo(control.AsSpan(40));
        control[43] = contract[42];
    }
}
