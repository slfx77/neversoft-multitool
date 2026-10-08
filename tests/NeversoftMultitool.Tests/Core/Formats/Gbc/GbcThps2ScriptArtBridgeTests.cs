using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps2SpriteArtService;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtServiceTests
{
    [Fact]
    public void ScriptCallsMatchAll2451SourceAnd644NativeSharedStateExpectations()
    {
        var catalog = Catalog();
        using var bridge = Golden("GbcThps2ScriptArtBridge.json");
        using var scripts = Golden("GbcThps2SpriteSequences.json");
        using var art = Golden("GbcThps2SpriteArtService.json");
        var root = bridge.RootElement;
        Assert.Equal(GbcThps2SpriteCatalog.SupportedSha256, root.GetProperty("sourceSha256").GetString());
        Assert.Equal(256900, root.GetProperty("originalInstructions").GetInt32());
        Assert.Equal(root.GetProperty("sourceFixtureSha256").GetString(),
            Hash(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2SpriteSequences.json"))));
        var output = Enumerable.Range(0, 512).Select(i => (byte)(i * 37 + 11)).ToArray();
        var history = Enumerable.Range(0, 2048).Select(i => (byte)(i * 73 + 19)).ToArray();
        var template = Bytes(art.RootElement, "controlTemplateHex");
        var service = Art.Restore(catalog, template, output, history);
        var source = scripts.RootElement.GetProperty("source").EnumerateArray()
            .ToDictionary(row => row.GetProperty("name").GetString()!);
        var count = 0;
        foreach (var row in root.GetProperty("source").EnumerateArray())
        {
            var script = source[row.GetProperty("name").GetString()!];
            var before = (byte[])template.Clone();
            MergeContract(before, Bytes(script, "beforeHex"));
            before[108] = row.GetProperty("inputBankShadow").GetByte();
            before[113] = row.GetProperty("inputRomBank").GetByte();
            var expected = (byte[])before.Clone();
            MergeContract(expected, Bytes(script, "afterHex"));
            expected[108] = row.GetProperty("outputBankShadow").GetByte();
            expected[113] = row.GetProperty("outputRomBank").GetByte();
            Check(before, expected, script.GetProperty("commands").GetArrayLength());
            count++;
        }

        Assert.Equal(2451, count);
        count = 0;
        foreach (var row in root.GetProperty("native").EnumerateArray())
        {
            Check(Bytes(row, "beforeControlHex"), Bytes(row, "afterControlHex"));
            count++;
        }

        Assert.Equal(644, count);
        return;

        void Check(byte[] before, byte[] expected, int? commands = null)
        {
            service.RestoreNativeState(before, output, history, 19);
            var result = service.AdvanceScriptCall();
            Assert.Equal(expected, result.State.NativeControl);
            Assert.Equal(output, result.State.Output);
            Assert.Equal(history, result.State.History);
            Assert.Equal(20UL, result.State.OperationOrdinal);
            Assert.Equal((ulong)result.Script.Commands.Count, result.Script.State.CommandOrdinal);
            if (commands.HasValue) Assert.Equal(commands.Value, result.Script.Commands.Count);
            Assert.Equal(result.Script.State.NativeBytes, result.State.CopyScriptContract());
        }
    }

    [Fact]
    public void NewScriptRequestsPreservePreparedArtAndTrustedSnapshotContinuation()
    {
        var catalog = Catalog();
        var service = PreparedFrameZero(catalog);
        var before = service.CaptureState();
        var result = service.AdvanceScriptCall(); // Original 4E3A requests frame 1, then waits.
        Assert.Equal(1, result.State.RequestedFrame);
        Assert.Equal(0, result.State.AppliedFrame);
        Assert.Equal(before.PreparedOwnership, result.State.PreparedOwnership);
        Assert.Equal(before.QueuedOwnership, result.State.QueuedOwnership);
        Assert.Equal(before.Output, result.State.Output);
        Assert.Equal(before.History, result.State.History);
        Assert.Equal(2UL, result.Script.State.CommandOrdinal);
        var restored = Art.Restore(catalog, result.State);
        var submitted = service.SubmitTransfer();
        var restoredSubmission = restored.SubmitTransfer();
        var transfer = Assert.Single(submitted.Transfers);
        var alias = Assert.Single(transfer.SourceOwnership.Aliases);
        Assert.Equal(0, alias.FrameIndex);
        Assert.Equal(0, alias.ContextIndex);
        Assert.Equal(catalog.ReadSource(catalog.Contexts[0].Frames[0].Art.StoredSource), transfer.Bytes);
        Assert.Equal(transfer.Sha256, Assert.Single(restoredSubmission.Transfers).Sha256);
        Assert.Equal(submitted.State.NativeControl, restoredSubmission.State.NativeControl);
        var next = service.AdvanceScriptCall();
        var restoredNext = restored.AdvanceScriptCall();
        Assert.Equal(3UL, next.Script.State.CommandOrdinal);
        Assert.Equal(next.Script.State.CommandOrdinal, restoredNext.Script.State.CommandOrdinal);
        Assert.Equal(next.State.NativeControl, restoredNext.State.NativeControl);
        Assert.Equal(submitted.State.SubmittedOwnership, next.State.SubmittedOwnership);

        // An explicit native restore discards logical ownership and command history.
        restored.RestoreNativeState(result.State.CopyNativeControl(), result.State.CopyOutput(), result.State.CopyHistory());
        Assert.Empty(restored.CaptureState().PreparedOwnership.Aliases);
        Assert.Equal(1UL, restored.AdvanceScriptCall().Script.State.CommandOrdinal);
    }

    [Fact]
    public void FailedScriptCallsRollBackSharedStateCountersAndTransferOwnership()
    {
        var catalog = Catalog();
        var service = PreparedFrameZero(catalog);
        var before = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.AdvanceScriptCall(new(MaxCommands: 1)));
        Unchanged();
        Assert.Throws<InvalidDataException>(() => service.AdvanceScriptCall(new(MaxSourceRecordBytes: 1)));
        Unchanged();
        Assert.Throws<ArgumentOutOfRangeException>(() => service.AdvanceScriptCall(new(MaxCommands: 0)));
        Unchanged();
        Assert.Throws<OperationCanceledException>(() => service.AdvanceScriptCall(token: new(true)));
        Unchanged();
        var continued = service.AdvanceScriptCall();
        Assert.Equal(2UL, continued.Script.State.CommandOrdinal);
        Assert.Equal(before.OperationOrdinal + 1, continued.State.OperationOrdinal);

        service.RestoreNativeState(before.CopyNativeControl(), before.CopyOutput(), before.CopyHistory(), ulong.MaxValue);
        Assert.Throws<OverflowException>(() => service.AdvanceScriptCall());
        Assert.Equal(ulong.MaxValue, service.CaptureState().OperationOrdinal);
        Assert.Equal(before.NativeControl, service.CaptureState().NativeControl);
        return;

        void Unchanged()
        {
            var after = service.CaptureState();
            Assert.Equal(before.OperationOrdinal, after.OperationOrdinal);
            Assert.Equal(before.NativeControl, after.NativeControl);
            Assert.Equal(before.Output, after.Output);
            Assert.Equal(before.History, after.History);
            Assert.Equal(before.PreparedOwnership, after.PreparedOwnership);
            Assert.Equal(before.QueuedOwnership, after.QueuedOwnership);
        }
    }

    private Art PreparedFrameZero(GbcThps2SpriteCatalog catalog)
    {
        var service = Fresh(catalog);
        service.RequestArt(0, 0);
        service.ServiceArt();
        service.PrepareTransfer();
        var script = service.CaptureState().CopyScriptContract();
        script[18] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(script.AsSpan(19), 0x4e3a);
        script[21] = 0;
        service.ApplyScriptState(script);
        return service;
    }

    private static void MergeContract(byte[] control, byte[] script)
    {
        script.AsSpan(0, 39).CopyTo(control);
        script.AsSpan(39, 3).CopyTo(control.AsSpan(40));
        control[43] = script[42];
    }
}
