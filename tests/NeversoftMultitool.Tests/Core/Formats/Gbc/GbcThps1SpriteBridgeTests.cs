using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps1SpriteArtService;
using Bridge = NeversoftMultitool.Core.Formats.Gbc.GbcThps1SpriteBridge;
using Sequencer = NeversoftMultitool.Core.Formats.Gbc.GbcThps1SpriteSequencer;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1SpriteBridgeTests(TestPaths paths)
{
    [Fact]
    public void All1962OriginalCallsMatchBothNativeViewsIncludingBusyPaletteScratchAndBankSelection()
    {
        var (programs, art) = Catalogs();
        using var golden = Golden("GbcThps1SpriteBridge.json");
        using var timeline = Golden("GbcThps1SpriteTimeline.json");
        var root = golden.RootElement;
        var sourceRows = timeline.RootElement.GetProperty("cases").EnumerateArray()
            .ToDictionary(row => S(row, "name"));
        Assert.Equal(84, Bridge.SharedGlobalAddresses.Count);
        Assert.Equal(root.GetProperty("sharedGlobalAddresses").EnumerateArray().Select(value => value.GetUInt16()),
            Bridge.SharedGlobalAddresses);
        Assert.Equal(29, Bridge.ObjectAddresses.Count);
        Assert.Equal(0xC800, Bridge.ObjectAddresses[0]);
        Assert.Equal(0xCBD4, Bridge.ObjectAddresses[^1]);
        Assert.Equal(1279, I(root, "sourceCases"));
        Assert.Equal(683, I(root, "nativeCases"));
        var inputSeed = Hex(root, "seedArtControlHex");
        var count = 0;
        var instructions = 0;
        var busyPalettes = 0;
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var source = sourceRows[S(row, "name")];
            Assert.Equal(Hex(source, "beforeObjectHex")[29], Hex(source, "afterObjectHex")[29]);
            var beforeArt = Changes(inputSeed, row.GetProperty("beforeChanges"));
            var afterArt = Changes(beforeArt, row.GetProperty("afterChanges"));
            Assert.Equal(S(row, "beforeSha256"), Hash(beforeArt));
            Assert.Equal(S(row, "afterSha256"), Hash(afterArt));
            var commandOrdinal = (ulong)count * 3;
            var operationOrdinal = (ulong)count * 7;
            var bridge = Bridge.Restore(programs, art, row.GetProperty("objectAddress").GetUInt16(),
                Contract(source, "before"), beforeArt, commandOrdinal, operationOrdinal);
            Assert.Equal(row.GetProperty("ownerSlot").ValueKind == JsonValueKind.Null
                ? null
                : (int?)I(row, "ownerSlot"), bridge.FixedOwnerSlot);
            var result = bridge.AdvanceScriptCall(token: TestContext.Current.CancellationToken);
            Assert.Equal(Contract(source, "after"), result.State.Script.CopyNativeBytes());
            Assert.Equal(afterArt, result.State.Artwork.CopyNativeControl());
            Assert.Equal(operationOrdinal, result.State.Artwork.OperationOrdinal);
            Assert.Equal(commandOrdinal + (ulong)result.Script.Commands.Count, result.State.Script.CommandOrdinal);
            Assert.Equal(source.GetProperty("commands").EnumerateArray()
                    .Select(command => (I(command, "address"), I(command, "opcode"))),
                result.Script.Commands.Select(command => ((int)command.Address, (int)command.Opcode)));
            Assert.Equal(2, result.State.Artwork.ReadNative(0xC021));
            Assert.Equal(2, result.State.Artwork.NativeControl[172]);
            busyPalettes += result.Script.Commands.Count(command => command.Outcome == "paletteBusy");
            instructions += I(row, "originalInstructions");
            count++;
        }

        Assert.Equal(1962, count);
        Assert.Equal(117672, instructions);
        Assert.Equal(12, busyPalettes);
    }

    [Fact]
    public void OriginalArtworkStagesSynchronizeOwnersAndSharedPalettesWithoutChangingOtherScriptBytes()
    {
        var (programs, art) = Catalogs();
        using var golden = Golden("GbcThps1SpriteArtwork.json");
        var root = golden.RootElement;
        var seed = Hex(root, "sourceSeedHex");
        var cases = root.GetProperty("sourceCases").EnumerateArray().Where(row =>
            S(row, "category") == "graphicsPalettePriority" ||
            S(row, "category") == "sourceOwnedApplication" && S(row, "name").EndsWith("frame_000", StringComparison.Ordinal));
        var sourceCases = 0;
        var paletteSubmissions = 0;
        foreach (var row in cases)
        {
            var initial = Changes(seed, row.GetProperty("inputChangesFromSeed"));
            foreach (var objectAddress in new ushort[] { 0xC93B, 0xC9A4, 0xCA53 })
            {
                var script = ScriptInput(initial, objectAddress, 0x552C, 3);
                var bridge = Bridge.Restore(programs, art, objectAddress, script, initial, 19, 23);
                var expected = initial;
                var operations = 0UL;
                foreach (var stage in row.GetProperty("stages").EnumerateArray())
                {
                    Assert.Equal(S(stage, "beforeSha256"), Hash(expected));
                    expected = Changes(expected, stage.GetProperty("nativeChanges"));
                    var result = I(stage, "entryPc") switch
                    {
                        0x28B2 => bridge.ServiceArt(token: TestContext.Current.CancellationToken),
                        0x0705 => bridge.PrepareTransfer(token: TestContext.Current.CancellationToken),
                        0x032D => bridge.SubmitTransfer(token: TestContext.Current.CancellationToken),
                        _ => throw new InvalidDataException("Unexpected original artwork entry")
                    };
                    operations++;
                    Assert.Equal(S(stage, "afterSha256"), Hash(expected));
                    Assert.Equal(expected, result.State.Artwork.CopyNativeControl());
                    var expectedScript = (byte[])script.Clone();
                    CopyArtAliases(expected, expectedScript, objectAddress);
                    Assert.Equal(expectedScript, result.State.Script.CopyNativeBytes());
                    Assert.Equal(19UL, result.State.Script.CommandOrdinal);
                    Assert.Equal(23UL + operations, result.State.Artwork.OperationOrdinal);
                    if (result.Artwork.Palette is not null)
                    {
                        paletteSubmissions++;
                        Assert.Empty(result.Artwork.Transfers);
                    }
                }
            }

            sourceCases++;
        }

        Assert.Equal(24, sourceCases);
        Assert.Equal(24, paletteSubmissions);
    }

    [Fact]
    public void ExplicitCallsRetainOlderPreparedIdentityAndUsePhysicalOwnersInsteadOfRequestSlots()
    {
        var (programs, art) = Catalogs();
        var native = EmptyArt();
        SetArt(native, 0xC433, 1);
        SetArt(native, 0xC434, 35);
        var service = Art.Restore(art, native, 100);
        var accepted = Assert.IsType<Art.Binding>(service.ServiceArt().QueuedPacket!.AcceptedBinding);
        Assert.Equal(35, accepted.Frame);
        var queuedArtwork = service.CaptureState();
        service.PrepareTransfer();
        var artwork = service.CaptureState();

        // C93B owns slot zero's frame field, but this script requests slot two.
        var scriptBytes = ScriptInput(artwork.CopyNativeControl(), 0xC93B, 0x553B, 2);
        var bridge = Bridge.Restore(programs, art, 0xC93B,
            Sequencer.Restore(programs, scriptBytes, 40).CaptureState(), artwork);
        var scripted = bridge.AdvanceScriptCall(token: TestContext.Current.CancellationToken);
        Assert.Equal(1, scripted.State.Artwork.ReadNative(0xC43B));
        Assert.Equal(11, scripted.State.Artwork.ReadNative(0xC43C));
        Assert.Equal(35, scripted.State.Script.NativeBytes[4]);
        Assert.Equal(accepted, scripted.State.Artwork.PreparedOwnership);
        Assert.Null(scripted.State.Artwork.QueuedOwnership[0]);
        Assert.Equal(102UL, scripted.State.Artwork.OperationOrdinal);
        var submitted = bridge.SubmitTransfer(token: TestContext.Current.CancellationToken);
        var transfer = Assert.Single(submitted.Artwork.Transfers);
        Assert.Equal(accepted, transfer.Ownership.AcceptedBinding);
        Assert.Equal(35, transfer.Ownership.AcceptedBinding!.Frame);
        var appliedOther = bridge.ServiceArt(token: TestContext.Current.CancellationToken);
        var other = Assert.IsType<Art.Binding>(appliedOther.Artwork.QueuedPacket!.AcceptedBinding);
        Assert.Equal(2, other.Slot);
        Assert.Equal(11, other.Frame);
        Assert.Equal(11, appliedOther.State.Artwork.ReadNative(0xC9A8));
        Assert.Equal(35, appliedOther.State.Script.NativeBytes[4]);
        Assert.Equal(accepted, appliedOther.State.Artwork.SubmittedOwnership!.AcceptedBinding);

        // Direct frame opcode 18 invalidates only its actual fixed owner's
        // applied identity. Queued/prepared packets keep their acceptance.
        foreach (var originalArt in new[] { queuedArtwork, artwork })
        {
            foreach (var objectAddress in new ushort[] { 0xC93B, 0xCA53 })
            {
                var bytes = ScriptInput(originalArt.CopyNativeControl(), objectAddress, 0x552C, 0);
                var direct = Bridge.Restore(programs, art, objectAddress,
                    Sequencer.Restore(programs, bytes).CaptureState(), originalArt);
                var result = direct.AdvanceScriptCall(token: TestContext.Current.CancellationToken);
                Assert.Equal(0, result.State.Script.NativeBytes[4]);
                Assert.Equal(originalArt.PreparedOwnership, result.State.Artwork.PreparedOwnership);
                Assert.Equal(originalArt.QueuedOwnership[0], result.State.Artwork.QueuedOwnership[0]);
                if (objectAddress == 0xC93B)
                {
                    Assert.Null(result.State.Artwork.AppliedOwnership[0]);
                    Assert.Equal(0, result.State.Artwork.ReadNative(0xC93F));
                }
                else
                {
                    Assert.Equal(accepted, result.State.Artwork.AppliedOwnership[0]);
                    Assert.Equal(35, result.State.Artwork.ReadNative(0xC93F));
                }
            }
        }

        var captured = bridge.CaptureState();
        var restored = Bridge.Restore(programs, art, captured);
        CheckState(captured, restored.CaptureState());
        restored.RestoreNativeState(captured.Script.CopyNativeBytes(), captured.Artwork.CopyNativeControl(), 99, 88);
        Assert.Equal(99UL, restored.CaptureState().Script.CommandOrdinal);
        Assert.Equal(88UL, restored.CaptureState().Artwork.OperationOrdinal);
        Assert.All(restored.CaptureState().Artwork.AppliedOwnership, value => Assert.Null(value));
        Assert.All(restored.CaptureState().Artwork.QueuedOwnership, value => Assert.Null(value));
        Assert.Null(restored.CaptureState().Artwork.PreparedOwnership);
        Assert.Null(restored.CaptureState().Artwork.SubmittedOwnership);
        Assert.Equal(accepted, captured.Artwork.SubmittedOwnership!.AcceptedBinding);
    }

    [Fact]
    public void InconsistentAliasesBoundsCancellationAndOrdinalOverflowPublishNeitherView()
    {
        var (programs, art) = Catalogs();
        var native = EmptyArt();
        var script = ScriptInput(native, 0xC93B, 0x553B, 0);
        var bridge = Bridge.Restore(programs, art, 0xC93B, script, native, 17, 29);
        var snapshot = bridge.CaptureState();
        Array.Fill(script, (byte)0);
        Array.Fill(native, (byte)0);
        Array.Fill(snapshot.Script.CopyNativeBytes(), (byte)0);
        Array.Fill(snapshot.Artwork.CopyNativeControl(), (byte)0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.Script.NativeBytes)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.Artwork.NativeControl)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)Bridge.SharedGlobalAddresses)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)Bridge.ObjectAddresses)[0] = 0);

        foreach (var address in Bridge.SharedGlobalAddresses.Append((ushort)0xC93F))
        {
            var wrong = snapshot.Artwork.CopyNativeControl();
            SetArt(wrong, address, (byte)(snapshot.Artwork.ReadNative(address) ^ 1));
            Assert.Throws<ArgumentException>(() => bridge.RestoreNativeState(snapshot.Script.CopyNativeBytes(), wrong));
            CheckState(snapshot, bridge.CaptureState());
        }

        foreach (var address in new ushort[] { 0xC000, 0xC801, 0xCBD5, 0xFFFF })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Bridge.Restore(programs, art, address,
                snapshot.Script.CopyNativeBytes(), snapshot.Artwork.CopyNativeControl()));
        }

        Assert.Throws<InvalidDataException>(() => bridge.AdvanceScriptCall(new Sequencer.ExecutionBounds(1)));
        CheckState(snapshot, bridge.CaptureState());
        Assert.Throws<InvalidDataException>(() => bridge.AdvanceScriptCall(new Sequencer.ExecutionBounds(MaxSourceRecordBytes: 1)));
        CheckState(snapshot, bridge.CaptureState());
        Assert.Throws<InvalidDataException>(() => bridge.RequestArt(0, 11, new Art.ExecutionBounds(MaxWrites: 1)));
        CheckState(snapshot, bridge.CaptureState());
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => bridge.AdvanceScriptCall(token: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => bridge.ServiceArt(token: canceled.Token));
        CheckState(snapshot, bridge.CaptureState());

        bridge.RestoreNativeState(snapshot.Script.CopyNativeBytes(), snapshot.Artwork.CopyNativeControl(), ulong.MaxValue, 0);
        var scriptOverflow = bridge.CaptureState();
        Assert.Throws<InvalidDataException>(() => bridge.AdvanceScriptCall());
        CheckState(scriptOverflow, bridge.CaptureState());
        bridge.RestoreNativeState(snapshot.Script.CopyNativeBytes(), snapshot.Artwork.CopyNativeControl(), 0, ulong.MaxValue);
        var artOverflow = bridge.CaptureState();
        Assert.Throws<InvalidDataException>(() => bridge.ServiceArt());
        CheckState(artOverflow, bridge.CaptureState());
    }

    private (GbcThps1SpriteProgramCatalog Programs, GbcThps1SpriteCatalog Art) Catalogs()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        var rom = File.ReadAllBytes(path);
        return (GbcThps1SpriteProgramCatalog.Load(rom, TestContext.Current.CancellationToken),
            GbcThps1SpriteCatalog.Load(rom, token: TestContext.Current.CancellationToken));
    }

    private JsonDocument Golden(string name)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    }

    private static byte[] Contract(JsonElement row, string phase)
    {
        var addresses = row.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetUInt16());
        var values = addresses.Zip(Hex(row, phase + "ContractHex")).ToDictionary(value => value.First, value => value.Second);
        return [.. Hex(row, phase + "ObjectHex"), .. Sequencer.GlobalAddresses.Select(address => values[address])];
    }

    private static byte[] ScriptInput(byte[] art, ushort objectAddress, ushort command, byte slot)
    {
        var bytes = Enumerable.Range(0, Sequencer.NativeContractBytes).Select(index => (byte)(index * 37 + 11)).ToArray();
        bytes[0] = 0xC6;
        bytes[14] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(15), command);
        bytes[17] = 0;
        bytes[29] = slot;
        CopyArtAliases(art, bytes, objectAddress);
        return bytes;
    }

    private static void CopyArtAliases(byte[] art, byte[] script, ushort objectAddress)
    {
        for (var index = 0; index < Sequencer.GlobalAddresses.Count; index++)
        {
            var address = Sequencer.GlobalAddresses[index];
            if (Bridge.SharedGlobalAddresses.Contains(address))
            {
                script[35 + index] = art[ArtIndex(address)];
            }
        }

        if (new ushort[] { 0xC93B, 0xC981, 0xC9A4, 0xC9C7 }.Contains(objectAddress))
        {
            script[4] = art[ArtIndex(objectAddress + 4)];
        }
    }

    private static byte[] EmptyArt()
    {
        var bytes = new byte[Art.NativeControlBytes];
        SetArt(bytes, 0xC02B, 0x11);
        return bytes;
    }

    private static int ArtIndex(int address)
    {
        var segment = Art.StateSegments.Single(value => value.Address.HasValue &&
            address >= value.Address && address < value.Address + value.Bytes);
        return segment.Offset + address - segment.Address!.Value;
    }

    private static void SetArt(byte[] bytes, int address, byte value)
    {
        bytes[ArtIndex(address)] = value;
    }

    private static void CheckState(Bridge.Snapshot expected, Bridge.Snapshot actual)
    {
        Assert.Equal(expected.ObjectAddress, actual.ObjectAddress);
        Assert.Equal(expected.Script.CopyNativeBytes(), actual.Script.CopyNativeBytes());
        Assert.Equal(expected.Script.CommandOrdinal, actual.Script.CommandOrdinal);
        Assert.Equal(expected.Artwork.CopyNativeControl(), actual.Artwork.CopyNativeControl());
        Assert.Equal(expected.Artwork.OperationOrdinal, actual.Artwork.OperationOrdinal);
        Assert.Equal(expected.Artwork.AppliedOwnership, actual.Artwork.AppliedOwnership);
        Assert.Equal(expected.Artwork.QueuedOwnership, actual.Artwork.QueuedOwnership);
        Assert.Equal(expected.Artwork.PreparedOwnership, actual.Artwork.PreparedOwnership);
        Assert.Equal(expected.Artwork.SubmittedOwnership, actual.Artwork.SubmittedOwnership);
    }

    private static byte[] Changes(byte[] before, JsonElement changes)
    {
        var result = (byte[])before.Clone();
        foreach (var change in changes.EnumerateArray())
        {
            Hex(change, "hex").CopyTo(result, I(change, "offset"));
        }

        return result;
    }

    private static int I(JsonElement row, string name) => row.GetProperty(name).GetInt32();
    private static string S(JsonElement row, string name) => row.GetProperty(name).GetString()!;
    private static byte[] Hex(JsonElement row, string name) => Convert.FromHexString(S(row, name));
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
