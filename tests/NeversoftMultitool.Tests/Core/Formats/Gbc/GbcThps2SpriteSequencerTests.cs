using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2SpriteSequencerTests(TestPaths paths)
{
    [Fact]
    public void All2451OriginalInstructionCasesMatchCompleteContractAndCommandOrder()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var rows = golden.RootElement.GetProperty("source");
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, Bytes(rows[0], "beforeHex"));
        var kinds = new HashSet<byte>();
        var selectors = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var before = Bytes(row, "beforeHex");
            sequencer.RestoreNativeState(before);
            var result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
            Equal(row, result);
            foreach (var command in result.Commands)
            {
                kinds.Add(command.Opcode);
            }

            if (before[18] == 1)
            {
                selectors++;
            }

            var sourceBytes = result.Commands.Sum(visit =>
                catalog.ScriptCommands.Single(command => command.Address == visit.Address).Source.Bytes);
            Assert.Equal(sourceBytes + (before[18] == 1 ? 2 : 0), result.SourceRecordBytes);
        }

        Assert.Equal(2451, rows.GetArrayLength());
        Assert.Equal(239, selectors);
        Assert.Equal(new byte[] { 0, 2, 8, 14, 16, 30, 32, 34, 46, 52, 66, 72 }, kinds.Order());
    }

    [Fact]
    public void All644RetainedNativeCallsMatchIncludingExplicitControllerAndArtBoundaries()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var rows = golden.RootElement.GetProperty("native");
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, Bytes(rows[0], "beforeHex"));
        var ordinal = 0UL;
        foreach (var row in rows.EnumerateArray())
        {
            // These are paired native calls. Replacing the complete input is
            // intentional: art drains and controller writes occurred between them.
            sequencer.RestoreNativeState(Bytes(row, "beforeHex"), ordinal);
            var result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
            Equal(row, result, ordinal);
            ordinal = result.State.CommandOrdinal;
        }

        Assert.Equal(644, rows.GetArrayLength());
        Assert.Equal(399, golden.RootElement.GetProperty("nativeGroups").EnumerateArray()
            .Sum(group => group.GetProperty("vmControlRestorations").GetInt32()));
    }

    [Fact]
    public void ArtRequestsKeepSameFrameFastPathAndDistinctBusyMasks()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, Case("art-busy-0-same-False"));
        foreach (var busy in new[] { 0, 1, 2, 3, 4 })
        {
            sequencer.RestoreNativeState(Case($"art-busy-{busy}-same-True"));
            Assert.Equal("sameRequestFastPath", sequencer.AdvanceCall(token: TestContext.Current.CancellationToken).Commands[0].Outcome);
            sequencer.RestoreNativeState(Case($"art-busy-{busy}-same-False"));
            var request = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
            Assert.Equal((busy & 3) != 0 ? "artBusy" : "artRequested", request.Commands[0].Outcome);
            if ((busy & 3) == 0)
            {
                Assert.Equal(1, request.State.ArtBusyFlags);
                Assert.Equal(0, request.State.ArtRequestProgress);
            }

            sequencer.RestoreNativeState(Case($"mode-busy-{busy}"));
            var mode = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
            if (busy != 0)
            {
                Assert.Equal("artBusy", mode.ReturnReason);
            }
        }

        byte[] Case(string name)
        {
            return Bytes(golden.RootElement.GetProperty("source").EnumerateArray()
                .Single(row => row.GetProperty("name").GetString() == name), "beforeHex");
        }
    }

    [Fact]
    public void WaitYieldsWhenItReachesZeroAndStopPreservesTheStoredPc()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var row = golden.RootElement.GetProperty("source").EnumerateArray()
            .Single(value => value.GetProperty("name").GetString() == "wait-counter-1");
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, Bytes(row, "beforeHex"));
        var result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
        Assert.Equal("wait", result.ReturnReason);
        Assert.Single(result.Commands);
        Assert.Equal(0, result.State.WaitCounter);
        Assert.Equal(0x4E31, result.State.ScriptAddressOrSelector);
        var stop = catalog.ScriptCommands.First(command => command.Opcode == 0);
        var native = result.State.CopyNativeBytes();
        BinaryPrimitives.WriteUInt16LittleEndian(native.AsSpan(19), stop.Address);
        sequencer.RestoreNativeState(native);
        result = sequencer.AdvanceCall(token: TestContext.Current.CancellationToken);
        Assert.Equal("stopped", result.ReturnReason);
        Assert.Equal(0, result.State.Phase);
        Assert.Equal(stop.Address, result.State.ScriptAddressOrSelector);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ImmutableSnapshotsAndExplicitReplacementKeepAllCallerOwnedBytes()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var row = golden.RootElement.GetProperty("source")[0];
        var bytes = Bytes(row, "beforeHex");
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, bytes, 71);
        var snapshot = sequencer.CaptureState();
        bytes[0] ^= 255;
        Assert.Equal(Bytes(row, "beforeHex"), snapshot.NativeBytes);
        var copy = snapshot.CopyNativeBytes();
        copy[0] ^= 255;
        Assert.Equal(Bytes(row, "beforeHex"), snapshot.NativeBytes);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 0);
        var restored = GbcThps2SpriteSequencer.Restore(catalog, snapshot);
        var result = restored.AdvanceCall(token: TestContext.Current.CancellationToken);
        Equal(row, result, 71);
        Assert.Equal(snapshot.NativeBytes, sequencer.CaptureState().NativeBytes);
        Assert.Throws<ArgumentException>(() => sequencer.RestoreNativeState(new byte[42]));
        Assert.Equal(snapshot.NativeBytes, sequencer.CaptureState().NativeBytes);
        Assert.Equal(71UL, sequencer.CaptureState().CommandOrdinal);
    }

    [Fact]
    public void BudgetsCancellationUnknownCommandsAndNullSelectorsRejectTransactionally()
    {
        var catalog = Catalog();
        using var golden = Golden();
        var row = golden.RootElement.GetProperty("source").EnumerateArray()
            .Single(value => value.GetProperty("name").GetString() == "source-501E");
        var bytes = Bytes(row, "beforeHex");
        var sequencer = GbcThps2SpriteSequencer.Restore(catalog, bytes, 9);
        Reject(() => sequencer.AdvanceCall(new GbcThps2SpriteSequencer.ExecutionBounds(1)));
        Reject(() => sequencer.AdvanceCall(new GbcThps2SpriteSequencer.ExecutionBounds(MaxSourceRecordBytes: 2)));
        Assert.Throws<OperationCanceledException>(() => sequencer.AdvanceCall(token: new CancellationToken(true)));
        Assert.Equal(bytes, sequencer.CaptureState().NativeBytes);
        Assert.Equal(9UL, sequencer.CaptureState().CommandOrdinal);
        sequencer.RestoreNativeState(bytes, ulong.MaxValue);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
        Assert.Equal(bytes, sequencer.CaptureState().NativeBytes);
        Assert.Equal(ulong.MaxValue, sequencer.CaptureState().CommandOrdinal);
        var invalid = (byte[])bytes.Clone();
        invalid[19] = invalid[20] = 0;
        sequencer.RestoreNativeState(invalid);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
        Assert.Equal(invalid, sequencer.CaptureState().NativeBytes);
        invalid[18] = 1;
        invalid[19] = (byte)catalog.ScriptRoots.First(root => root.IsNull).Index;
        sequencer.RestoreNativeState(invalid);
        Assert.Throws<InvalidDataException>(() => sequencer.AdvanceCall(token: TestContext.Current.CancellationToken));
        Assert.Equal(invalid, sequencer.CaptureState().NativeBytes);

        void Reject(Action action)
        {
            Assert.Throws<InvalidDataException>(action);
            Assert.Equal(bytes, sequencer.CaptureState().NativeBytes);
            Assert.Equal(9UL, sequencer.CaptureState().CommandOrdinal);
        }
    }

    private static void Equal(JsonElement expected, GbcThps2SpriteSequencer.OperationResult actual, ulong ordinal = 0)
    {
        Assert.Equal(Bytes(expected, "afterHex"), actual.State.NativeBytes);
        var commands = expected.GetProperty("commands");
        Assert.Equal(commands.GetArrayLength(), actual.Commands.Count);
        for (var i = 0; i < actual.Commands.Count; i++)
        {
            Assert.Equal(commands[i].GetProperty("address").GetUInt16(), actual.Commands[i].Address);
            Assert.Equal(commands[i].GetProperty("opcode").GetByte(), actual.Commands[i].Opcode);
            Assert.Equal(ordinal + (ulong)i, actual.Commands[i].Ordinal);
        }

        Assert.Equal(ordinal + (ulong)actual.Commands.Count, actual.State.CommandOrdinal);
        Assert.Equal(expected.GetProperty("soundRequests").EnumerateArray()
                .Select(row => (row.GetProperty("address").GetUInt16(), row.GetProperty("selector").GetByte())),
            actual.Commands.Where(row => row.ExternalSoundRequest.HasValue)
                .Select(row => (row.Address, row.ExternalSoundRequest!.Value)));
    }

    private GbcThps2SpriteCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return GbcThps2SpriteCatalog.Load(File.ReadAllBytes(path));
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2SpriteSequences.json")));
    }

    private static byte[] Bytes(JsonElement row, string name)
    {
        return Convert.FromHexString(row.GetProperty(name).GetString()!);
    }
}