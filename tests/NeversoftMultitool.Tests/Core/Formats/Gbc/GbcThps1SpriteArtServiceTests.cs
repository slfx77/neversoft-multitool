using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps1SpriteArtService;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1SpriteArtServiceTests(TestPaths paths)
{
    [Fact]
    public void All1456Bindings360RawSourcesAndEightDescriptorAliasesMatchIndependentOriginalCensus()
    {
        using var golden = Golden();
        var root = golden.RootElement;
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), Hex(root, "sourceSeedHex"));
        Assert.Equal(S(root, "romSha256"), service.RomSha256);
        Assert.Equal(175, Art.NativeControlBytes);
        Assert.Equal(1456, service.Bindings.Count);
        foreach (var (segment, index) in Art.StateSegments.Select((value, index) => (value, index)))
        {
            var expected = root.GetProperty("stateSegments")[index];
            Assert.Equal(S(expected, "name"), segment.Name);
            Assert.Equal(I(expected, "offset"), segment.Offset);
            Assert.Equal(I(expected, "bytes"), segment.Bytes);
            Assert.Equal(expected.GetProperty("address").ValueKind == JsonValueKind.Null
                ? null
                : expected.GetProperty("address").GetUInt16(), segment.Address);
        }

        var raw = root.GetProperty("rawSources");
        foreach (var binding in service.Bindings)
        {
            var expected = root.GetProperty("bindings")[binding.Index];
            var source = raw[I(expected, "sourceIndex")];
            Assert.Equal(I(expected, "slot"), binding.Slot);
            Assert.Equal(I(expected, "mode"), binding.Mode);
            Assert.Equal(I(expected, "frame"), binding.Frame);
            Assert.Equal(I(expected, "ownerAddress"), binding.OwnerAddress);
            Assert.Equal(I(expected, "destinationAddress"), binding.DestinationAddress);
            Assert.Equal(I(expected, "bytes"), binding.Bytes);
            Assert.Equal(0, binding.VramBank);
            Assert.Equal(S(expected, "descriptorHex"), binding.DescriptorHex);
            CheckSource(source.GetProperty("source"), binding.Source);
            Assert.Equal(Hex(source, "rawHex"), service.ReadSource(binding));
        }

        Assert.Equal(360, service.Bindings.Select(value => value.Source).Distinct().Count());
        var groups = service.Bindings.GroupBy(value => value.DescriptorHex)
            .ToDictionary(value => value.Key, value => value.ToArray());
        Assert.Equal(1440, groups.Count);
        Assert.Equal(8, groups.Values.Count(value => value.Length == 3));
        foreach (var expected in root.GetProperty("descriptorCandidates").EnumerateArray())
        {
            var actual = groups[S(expected, "descriptorHex")];
            Assert.Equal(expected.GetProperty("bindingIndices").EnumerateArray().Select(value => value.GetInt32()),
                actual.Select(value => value.Index));
            if (actual.Length > 1)
            {
                Assert.Equal([35, 52, 53], actual.Select(value => value.Frame));
            }
        }
    }

    [Fact]
    public void All1552SourceCasesMatchEveryNativeByteOriginalWriteAndOrderedDmaOrPalettePort()
    {
        using var golden = Golden();
        var root = golden.RootElement;
        var seed = Hex(root, "sourceSeedHex");
        Assert.Equal(S(root, "sourceSeedSha256"), Hash(seed));
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), seed);
        var count = 0;
        var instructions = 0;
        var paletteCount = 0;
        var ownedCount = 0;
        foreach (var row in root.GetProperty("sourceCases").EnumerateArray())
        {
            var state = Changes(seed, row.GetProperty("inputChangesFromSeed"));
            Assert.Equal(S(row, "beforeSha256"), Hash(state));
            service.RestoreNativeState(state);
            foreach (var stage in row.GetProperty("stages").EnumerateArray())
            {
                var result = CheckStage(stage, service, ref state, S(row, "name"));
                instructions += I(stage, "originalInstructions");
                if (result.Palette is not null)
                {
                    paletteCount++;
                    Assert.Empty(result.Transfers);
                    var beforePalette = Enumerable.Repeat((byte)0xA7, 64).ToArray();
                    var actual = Art.MaterializeObjectPalette(beforePalette, result.Palette);
                    var expected = (byte[])beforePalette.Clone();
                    state.AsSpan(87 + result.Palette.Slot * 8, 8).CopyTo(expected.AsSpan(result.Palette.Slot * 8));
                    Assert.Equal(expected, actual);
                    Assert.All(beforePalette, value => Assert.Equal(0xA7, value));
                }

                if (result.QueuedPacket is not null && S(row, "category") == "sourceOwnedApplication")
                {
                    ownedCount++;
                    var binding = Assert.IsType<GbcThps1SpriteArtService.Binding>(result.QueuedPacket.AcceptedBinding);
                    Assert.Equal(S(row, "queuedDescriptorHex"), binding.DescriptorHex);
                    Assert.Equal($"slot_{binding.Slot}_mode_{binding.Mode}_frame_{binding.Frame:D3}", S(row, "name"));
                    Assert.Equal(binding, result.State.AppliedOwnership[binding.Slot]);
                    Assert.Equal(binding, result.State.QueuedOwnership[0]);
                }
            }

            count++;
        }

        Assert.Equal(1552, count);
        Assert.Equal(1456, ownedCount);
        Assert.Equal(564891, instructions);
        Assert.Equal(8, paletteCount);
    }

    [Fact]
    public void All50RetainedNativeApplicationIntervalsMatchWithoutApplyingExternalHudChanges()
    {
        using var golden = Golden();
        var root = golden.RootElement;
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), Hex(root, "sourceSeedHex"));
        var addresses = Art.StateSegments.Where(value => value.Address.HasValue)
            .SelectMany(value => Enumerable.Range(value.Address!.Value, value.Bytes)).ToHashSet();
        var count = 0;
        var accepted = 0;
        var originalInstructions = 0;
        foreach (var row in root.GetProperty("nativeCases").EnumerateArray())
        {
            service.RestoreNativeState(Hex(row, "beforeHex"));
            var actual = service.ServiceArt(token: TestContext.Current.CancellationToken);
            Assert.Equal(Hex(row, "serviceAfterHex"), actual.State.CopyNativeControl());
            var expectedWrites = Unpack(Hex(row, "serviceWritesHex")).Where(value => addresses.Contains(value.Address))
                .ToArray();
            Assert.Equal(expectedWrites, actual.NativeWrites);
            var nativeEnd = Changes(actual.State.CopyNativeControl(), row.GetProperty("externalHudStateChanges"));
            Assert.Equal(Hex(row, "nativeAfterWramHex"), nativeEnd.AsSpan(0, 171).ToArray());
            Assert.Equal(171, I(row, "observedWramBytes"));
            Assert.Equal([171, 172, 173, 174],
                row.GetProperty("unobservedNativeOffsets").EnumerateArray().Select(value => value.GetInt32()));
            Assert.Empty(actual.RegisterWrites);
            Assert.Empty(actual.Transfers);
            Assert.Null(actual.Palette);
            if (actual.QueuedPacket is not null)
            {
                accepted++;
            }

            originalInstructions += I(row, "originalInstructions");
            count++;
        }

        Assert.Equal(50, count);
        Assert.Equal(10, accepted);
        Assert.Equal(5916, originalInstructions);
    }

    [Fact]
    public void RawRestoreRetainsAmbiguousPacketsAndOlderPreparedBytesUnlessExplicitlyPreparedAgain()
    {
        using var golden = Golden();
        var root = golden.RootElement;
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), Hex(root, "sourceSeedHex"));
        foreach (var row in root.GetProperty("restoreCases").EnumerateArray())
        {
            var state = Hex(row, "beforeHex");
            service.RestoreNativeState(state);
            var payload = service.InspectRawPayload(I(row, "payloadIndex"));
            Assert.Null(payload.AcceptedBinding);
            Assert.Contains(I(row, "originalBindingIndex"), payload.CandidateBindingIndices);
            if (I(row, "originalBindingIndex") == 35)
            {
                Assert.Equal([35, 52, 53], payload.CandidateBindingIndices);
            }

            var prepared = CheckStage(row.GetProperty("prepare"), service, ref state, S(row, "name"));
            Assert.Null(prepared.PreparedPacket!.AcceptedBinding);
            var external = Changes(state, row.GetProperty("externalRestoreChanges"));
            service.RestoreNativeState(external);
            Assert.All(service.CaptureState().AppliedOwnership, Assert.Null);
            Assert.All(service.CaptureState().QueuedOwnership, Assert.Null);
            Assert.Null(service.CaptureState().PreparedOwnership);
            Assert.Null(service.CaptureState().SubmittedOwnership);
            state = (byte[])external.Clone();
            var oldSubmit = CheckStage(row.GetProperty("submit"), service, ref state, S(row, "name"));
            var old = Assert.Single(oldSubmit.Transfers);
            Assert.Equal(S(row, "storedPacketHex"), old.Ownership.Packet.DescriptorHex);
            Assert.Null(old.Ownership.AcceptedBinding);
            service.RestoreNativeState(external);
            state = (byte[])external.Clone();
            Assert.Equal(4, service.CaptureState().ReadNative(0xC078) & 4);
            foreach (var stage in row.GetProperty("reprepareAlternative").EnumerateArray())
            {
                var result = CheckStage(stage, service, ref state, S(row, "name"));
                if (result.Transfers.Count == 0)
                {
                    continue;
                }

                var replacement = Assert.Single(result.Transfers);
                Assert.Equal(S(row, "newerPacketHex"), replacement.Ownership.Packet.DescriptorHex);
                Assert.NotEqual(old.Sha256, replacement.Sha256);
                Assert.Null(replacement.Ownership.AcceptedBinding);
            }
        }
    }

    [Fact]
    public void RetainedNativeVramRangesAndBothOverlappingUploadOrdersMatchIndependentBytes()
    {
        using var golden = Golden();
        var root = golden.RootElement;
        var seed = Hex(root, "sourceSeedHex");
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), seed);
        var native = root.GetProperty("nativeVram");
        var vramBase = Hex(native, "baseVramHex");
        Assert.Equal(S(native, "baseVramSha256"), Hash(vramBase));
        var observedBytes = 0;
        var ordinaryBytes = 0;
        foreach (var row in native.GetProperty("snapshots").EnumerateArray())
        {
            var observed = Changes(vramBase, row.GetProperty("vramChangesFromBase"));
            Assert.Equal(S(row, "vramSha256"), Hash(observed));
            var packet = row.GetProperty("acceptedPacket");
            var transfer = SubmitRaw(service, seed, S(packet, "hex"));
            Assert.Null(transfer.Ownership.AcceptedBinding);
            Assert.Equal(Hex(row, "nativeRangeHex"), transfer.CopyBytes());
            Assert.Equal(S(row, "sourceBytesSha256"), transfer.Sha256);
            Assert.Equal(transfer.CopyBytes(),
                observed.AsSpan(transfer.DestinationAddress - 0x8000, transfer.Bytes).ToArray());
            var materialized = Art.MaterializeVram(vramBase, [transfer], TestContext.Current.CancellationToken);
            Assert.Equal(transfer.CopyBytes(),
                materialized.CopyBytes().AsSpan(transfer.DestinationAddress - 0x8000, transfer.Bytes).ToArray());
            observedBytes += transfer.Bytes;
        }

        foreach (var row in native.GetProperty("ordinaryRanges").EnumerateArray())
        {
            var source = row.GetProperty("source");
            var packet = new GbcThps1SpriteArtService.Packet(source.GetProperty("bank").GetByte(), I(source, "bytes"),
                row.GetProperty("destinationAddress").GetUInt16(), source.GetProperty("address").GetUInt16());
            var transfer = SubmitRaw(service, seed, packet.DescriptorHex);
            Assert.Null(transfer.Ownership.AcceptedBinding);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("acceptedFrameIdentity").ValueKind);
            Assert.Equal(Hex(row, "nativeRangeHex"), transfer.CopyBytes());
            ordinaryBytes += transfer.Bytes;
        }

        Assert.Equal(5120, observedBytes);
        Assert.Equal(10752, ordinaryBytes);
        var overlap = root.GetProperty("orderedOverlap");
        var initial = Enumerable.Range(0, 16384).Select(value => unchecked((byte)(value * 7 + 13))).ToArray();
        Assert.Equal(S(overlap, "seedSha256"), Hash(initial));
        Assert.Equal(64, I(overlap, "overlapBytes"));
        var outcomes = new List<string>();
        foreach (var row in overlap.GetProperty("cases").EnumerateArray())
        {
            var transfers = row.GetProperty("bindingOrder").EnumerateArray().Select(value =>
                AcceptedTransfer(service, seed, service.Bindings[value.GetInt32()])).ToArray();
            var first = Art.MaterializeVram(initial, [transfers[0]], TestContext.Current.CancellationToken);
            var second = Art.MaterializeVram(first, [transfers[1]], TestContext.Current.CancellationToken);
            Assert.Equal(transfers[1], Assert.Single(second.CompleteUploads));
            Assert.Equal(transfers[0], Assert.Single(first.CompleteUploads));
            Assert.Equal(S(row, "afterVramSha256"), second.Sha256);
            Assert.Equal(Changes(initial, row.GetProperty("changesFromBase")), second.CopyBytes());
            Assert.Equal(second.CopyBytes(), Art.MaterializeVram(initial, transfers, TestContext.Current.CancellationToken).CopyBytes());
            Assert.Equal(S(overlap, "seedSha256"), Hash(initial));
            outcomes.Add(second.Sha256);
        }

        Assert.Equal(2, outcomes.Distinct().Count());
    }

    [Fact]
    public void RequestHelperAndTrustedSnapshotsKeepAcceptedIdentitySeparateFromNewRequests()
    {
        using var golden = Golden();
        var seed = Hex(golden.RootElement, "sourceSeedHex");
        var catalog = GbcThps1SpriteCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        var service = Art.Restore(catalog, seed);
        foreach (var slot in Enumerable.Range(0, 4))
        {
            foreach (var frame in new byte[] { 0, 35, 53, 63, 64, 127, 255 })
            {
                var input = (byte[])seed.Clone();
                input[151 + slot * 4] = 0xFE;
                input[152 + slot * 4] = unchecked((byte)(frame + 1));
                input[153 + slot * 4] = 3;
                service.RestoreNativeState(input);
                var result = service.RequestArt(slot, frame, token: TestContext.Current.CancellationToken);
                var expected = (byte[])input.Clone();
                expected[152 + slot * 4] = frame;
                expected[151 + slot * 4] = 1;
                Assert.Equal(expected, result.State.CopyNativeControl());
                Assert.Equal("requested", result.Outcome);
                Assert.Equal([
                    new GbcThps1SpriteArtService.NativeWrite(0x28AC, (ushort)(0xC434 + slot * 4), frame),
                new GbcThps1SpriteArtService.NativeWrite(0x28AF, (ushort)(0xC433 + slot * 4), 1)
               ], result.NativeWrites);
                var same = service.RequestArt(slot, frame, token: TestContext.Current.CancellationToken);
                Assert.Equal("sameRequest", same.Outcome);
                Assert.Empty(same.NativeWrites);
                Assert.Equal(expected, same.State.CopyNativeControl());
            }
        }

        var aliasInput = (byte[])seed.Clone();
        aliasInput[152] = 52;
        service.RestoreNativeState(aliasInput, 19);
        var accepted = service.ServiceArt(token: TestContext.Current.CancellationToken);
        var binding = Assert.IsType<GbcThps1SpriteArtService.Binding>(accepted.QueuedPacket!.AcceptedBinding);
        Assert.Equal(52, binding.Frame);
        Assert.Equal(3, accepted.QueuedPacket.CandidateBindingIndices.Count);
        var snapshot = service.CaptureState();
        var restored = Art.Restore(catalog, snapshot);
        restored.RequestArt(0, 53, token: TestContext.Current.CancellationToken);
        var prepared = restored.PrepareTransfer(token: TestContext.Current.CancellationToken);
        Assert.Equal(binding, prepared.PreparedPacket!.AcceptedBinding);
        var submitted = Assert.Single(restored.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers);
        Assert.Equal(52, submitted.Ownership.AcceptedBinding!.Frame);
        Assert.Equal(53, restored.CaptureState().ReadNative(0xC434));
        Assert.Equal(52, restored.CaptureState().ReadNative(0xC93F));
        Assert.Equal(20UL, snapshot.OperationOrdinal);
        Assert.Equal(binding, snapshot.QueuedOwnership[0]);
        Assert.Equal(52, service.CaptureState().ReadNative(0xC434));
        var raw = Art.Restore(catalog, snapshot.CopyNativeControl());
        raw.PrepareTransfer(token: TestContext.Current.CancellationToken);
        Assert.Null(Assert.Single(raw.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers).Ownership.AcceptedBinding);
        service.RestoreNativeState(snapshot.CopyNativeControl());
        Assert.All(service.CaptureState().AppliedOwnership, Assert.Null);
        Assert.All(service.CaptureState().QueuedOwnership, Assert.Null);
    }

    [Fact]
    public void OwnershipViewsCopiesAndFailedCallsAreImmutableAndTransactional()
    {
        var rom = Rom();
        var catalog = GbcThps1SpriteCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var seed = Hex(golden.RootElement, "sourceSeedHex");
        var input = (byte[])seed.Clone();
        var service = Art.Restore(catalog, input, 7);
        var initial = service.CaptureState();
        Array.Fill(rom, (byte)0);
        Array.Fill(input, (byte)0);
        Assert.Equal(seed, service.CaptureState().CopyNativeControl());
        Array.Fill(initial.CopyNativeControl(), (byte)0);
        Assert.Equal(seed, initial.CopyNativeControl());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)initial.NativeControl)[0] = 0);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteArtService.Binding>)service.Bindings)[0] = service.Bindings[1]);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteArtService.StateSegment>)Art.StateSegments)[0] = Art.StateSegments[1]);
        Assert.Throws<ArgumentException>(() => Art.Restore(catalog, new byte[174]));
        Assert.Throws<ArgumentException>(() => service.RestoreNativeState(new byte[176]));
        CheckUnchanged(initial, service);
        Assert.Throws<ArgumentOutOfRangeException>(() => service.RequestArt(4, 0, token: TestContext.Current.CancellationToken));
        CheckUnchanged(initial, service);
        Assert.Throws<ArgumentOutOfRangeException>(() => service.InspectRawPayload(-1));
        Assert.Throws<ArgumentException>(() => service.ReadSource(service.Bindings[0] with { Slot = 1 }));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => service.ServiceArt(token: canceled.Token));
        CheckUnchanged(initial, service);
        Assert.Throws<InvalidDataException>(() =>
            service.ServiceArt(new GbcThps1SpriteArtService.ExecutionBounds(MaxWrites: 3), TestContext.Current.CancellationToken));
        CheckUnchanged(initial, service);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            service.ServiceArt(new GbcThps1SpriteArtService.ExecutionBounds(257), TestContext.Current.CancellationToken));
        CheckUnchanged(initial, service);
        var accepted = service.ServiceArt(token: TestContext.Current.CancellationToken);
        var acceptedSnapshot = service.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            service.PrepareTransfer(new GbcThps1SpriteArtService.ExecutionBounds(MaxWrites: 2), TestContext.Current.CancellationToken));
        CheckUnchanged(acceptedSnapshot, service);
        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        var preparedSnapshot = service.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            service.SubmitTransfer(new GbcThps1SpriteArtService.ExecutionBounds(191), TestContext.Current.CancellationToken));
        CheckUnchanged(preparedSnapshot, service);
        Assert.Throws<InvalidDataException>(() =>
            service.SubmitTransfer(new GbcThps1SpriteArtService.ExecutionBounds(MaxWrites: 2), TestContext.Current.CancellationToken));
        CheckUnchanged(preparedSnapshot, service);
        var transfer = Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers);
        var source = service.ReadSource(service.Bindings[0]);
        Assert.Equal(source, transfer.CopyBytes());
        Array.Fill(source, (byte)0);
        Array.Fill(transfer.CopyBytes(), (byte)0);
        Assert.Equal(service.ReadSource(service.Bindings[0]), transfer.CopyBytes());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)transfer.Data)[0] = 0);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<int>)accepted.QueuedPacket!.CandidateBindingIndices)[0] = 1455);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteArtService.Binding?>)acceptedSnapshot.AppliedOwnership)[0] = null);
        var vram = Art.MaterializeVram(new byte[16384], [transfer], TestContext.Current.CancellationToken);
        var savedVram = vram.CopyBytes();
        Array.Fill(vram.CopyBytes(), (byte)0);
        Assert.Equal(savedVram, vram.CopyBytes());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)vram.Data)[0] = 1);
        Assert.Throws<ArgumentException>(() => Art.MaterializeVram(new byte[8192], [transfer], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => Art.MaterializeVram(vram, [transfer], canceled.Token));
        Assert.Throws<InvalidDataException>(() => Art.MaterializeVram(vram, Enumerable.Repeat(transfer, 4097), TestContext.Current.CancellationToken));
        Assert.Equal(savedVram, vram.CopyBytes());
        service.RestoreNativeState(seed, ulong.MaxValue);
        var exhausted = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.ServiceArt(token: TestContext.Current.CancellationToken));
        CheckUnchanged(exhausted, service);
    }

    [Fact]
    public void UnsupportedGraphicsRemainExplicitBoundariesAndInvalidRequestsAreReadOnlyAfterEligibility()
    {
        using var golden = Golden();
        var seed = Hex(golden.RootElement, "sourceSeedHex");
        var service = Art.Restore(GbcThps1SpriteCatalog.Load(Rom(), token: TestContext.Current.CancellationToken), seed);
        var invalid = (byte[])seed.Clone();
        invalid[152] = 255;
        invalid[153] = 255;
        foreach (var gate in new[] { 0xC041, 0xC057, 0xC078, 0xC02F })
        {
            var bytes = (byte[])invalid.Clone();
            Set(bytes, gate, 1);
            service.RestoreNativeState(bytes);
            Assert.Equal("busy", service.ServiceArt(token: TestContext.Current.CancellationToken).Outcome);
            Assert.Equal(bytes, service.CaptureState().CopyNativeControl());
        }

        invalid[151] = 254;
        service.RestoreNativeState(invalid);
        Assert.Equal("idle", service.ServiceArt(token: TestContext.Current.CancellationToken).Outcome);
        invalid[151] = 3;
        service.RestoreNativeState(invalid);
        var before = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.ServiceArt(token: TestContext.Current.CancellationToken));
        CheckUnchanged(before, service);
        service.RestoreNativeState(seed);
        service.ServiceArt(token: TestContext.Current.CancellationToken);
        var queued = service.CaptureState().CopyNativeControl();
        foreach (var (address, value) in new[] { (0xC02F, 1), (0xC041, 2), (0xC042, 1), (0xC043, 2), (0xC047, 0xFF) })
        {
            var bytes = (byte[])queued.Clone();
            Set(bytes, address, (byte)value);
            service.RestoreNativeState(bytes);
            before = service.CaptureState();
            Assert.Throws<InvalidDataException>(() => service.PrepareTransfer(token: TestContext.Current.CancellationToken));
            CheckUnchanged(before, service);
        }

        service.RestoreNativeState(queued);
        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        var prepared = service.CaptureState().CopyNativeControl();
        foreach (var (address, value) in new[] { (0xC02B, 0), (0xC078, 5), (0xC078, 0x44), (0xC07A, 0xFF) })
        {
            var bytes = (byte[])prepared.Clone();
            Set(bytes, address, (byte)value);
            service.RestoreNativeState(bytes);
            before = service.CaptureState();
            Assert.Throws<InvalidDataException>(() => service.SubmitTransfer(token: TestContext.Current.CancellationToken));
            CheckUnchanged(before, service);
        }

        prepared[174] = 1;
        service.RestoreNativeState(prepared);
        before = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.SubmitTransfer(token: TestContext.Current.CancellationToken));
        CheckUnchanged(before, service);
        foreach (var flags in new byte[] { 8, 16, 32 })
        {
            var bytes = (byte[])seed.Clone();
            Set(bytes, 0xC078, flags);
            service.RestoreNativeState(bytes);
            before = service.CaptureState();
            Assert.Throws<InvalidDataException>(() => service.SubmitTransfer(token: TestContext.Current.CancellationToken));
            CheckUnchanged(before, service);
        }

        foreach (var producer in new byte[] { 1, 2, 3 })
        {
            var bytes = (byte[])seed.Clone();
            Set(bytes, 0xC10C, producer);
            service.RestoreNativeState(bytes);
            before = service.CaptureState();
            Assert.Throws<InvalidDataException>(() => service.SubmitTransfer(token: TestContext.Current.CancellationToken));
            CheckUnchanged(before, service);
        }
    }

    private static Art.OperationResult CheckStage(JsonElement expected, Art service, ref byte[] state, string name)
    {
        Assert.Equal(S(expected, "beforeSha256"), Hash(state));
        Assert.Equal(state, service.CaptureState().CopyNativeControl());
        var next = Changes(state, expected.GetProperty("nativeChanges"));
        Assert.Equal(S(expected, "afterSha256"), Hash(next));
        var result = I(expected, "entryPc") switch
        {
            0x28B2 => service.ServiceArt(),
            0x0705 => service.PrepareTransfer(),
            0x032D => service.SubmitTransfer(),
            _ => throw new InvalidDataException("Unknown independent fixture entry")
        };
        Assert.True(next.SequenceEqual(result.State.CopyNativeControl()),
            $"{name}: native state at {I(expected, "entryPc"):X4}");
        Assert.Equal(Unpack(Hex(expected, "contractWritesHex")), result.NativeWrites);
        Assert.Equal(Unpack(Hex(expected, "ioWritesHex")), result.RegisterWrites.Select(value =>
            new GbcThps1SpriteArtService.NativeWrite(value.InstructionAddress, value.Register, value.Value)));
        Assert.All(result.RegisterWrites, value =>
        {
            Assert.Equal(next[172], value.RomBank);
            Assert.Equal(next[173], value.WramBank);
            Assert.Equal(next[174], value.VramBank);
        });
        var commands = expected.GetProperty("dmaCommands");
        Assert.Equal(commands.GetArrayLength(), result.Transfers.Count);
        foreach (var (transfer, index) in result.Transfers.Select((value, index) => (value, index)))
        {
            var command = commands[index];
            Assert.Equal(I(command, "pc"), transfer.InstructionAddress);
            Assert.Equal(I(command, "bank"), transfer.SourceBank);
            Assert.Equal(I(command, "sourceAddress"), transfer.SourceAddress);
            Assert.Equal(I(command, "destinationAddress"), transfer.DestinationAddress);
            Assert.Equal(I(command, "bytes"), transfer.Bytes);
            Assert.Equal(I(command, "vramBank"), transfer.VramBank);
            Assert.Equal(I(command, "control"), transfer.Control);
            Assert.Equal(Hash(transfer.CopyBytes()), transfer.Sha256);
        }

        Assert.Equal(result.Transfers.Sum(value => value.Bytes), result.SourceBytes);
        state = next;
        return result;
    }

    private static Art.Transfer AcceptedTransfer(Art service, byte[] seed, Art.Binding binding)
    {
        var state = (byte[])seed.Clone();
        Array.Clear(state, 151, 16);
        state[151 + binding.Slot * 4] = 1;
        state[152 + binding.Slot * 4] = (byte)binding.Frame;
        state[153 + binding.Slot * 4] = (byte)binding.Mode;
        service.RestoreNativeState(state);
        service.ServiceArt();
        service.PrepareTransfer();
        return Assert.Single(service.SubmitTransfer().Transfers);
    }

    private static Art.Transfer SubmitRaw(Art service, byte[] seed, string descriptor)
    {
        var state = (byte[])seed.Clone();
        var raw = Convert.FromHexString(descriptor);
        Set(state, 0xC078, 4);
        Set(state, 0xC07A, raw[0]);
        Set(state, 0xC07B, raw[1]);
        for (var i = 0; i < 4; i++)
        {
            Set(state, 0xC07C + i, raw[3 + i]);
        }

        service.RestoreNativeState(state);
        return Assert.Single(service.SubmitTransfer().Transfers);
    }

    private static void CheckUnchanged(Art.Snapshot expected, Art actual)
    {
        var after = actual.CaptureState();
        Assert.Equal(expected.CopyNativeControl(), after.CopyNativeControl());
        Assert.Equal(expected.OperationOrdinal, after.OperationOrdinal);
        Assert.Equal(expected.AppliedOwnership, after.AppliedOwnership);
        Assert.Equal(expected.QueuedOwnership, after.QueuedOwnership);
        Assert.Equal(expected.PreparedOwnership, after.PreparedOwnership);
        Assert.Equal(expected.SubmittedOwnership, after.SubmittedOwnership);
    }

    private static void CheckSource(JsonElement expected, GbcThps1SpriteCatalog.Source actual)
    {
        Assert.Equal(I(expected, "bank"), actual.Bank);
        Assert.Equal(I(expected, "address"), actual.Address);
        Assert.Equal(I(expected, "romOffset"), actual.RomOffset);
        Assert.Equal(I(expected, "bytes"), actual.Bytes);
        Assert.Equal(I(expected, "romEndExclusive"), actual.RomEndExclusive);
        Assert.Equal(S(expected, "sha256"), actual.Sha256);
    }

    private static GbcThps1SpriteArtService.NativeWrite[] Unpack(byte[] bytes)
    {
        Assert.Equal(0, bytes.Length % 5);
        var result = new GbcThps1SpriteArtService.NativeWrite[bytes.Length / 5];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new GbcThps1SpriteArtService.NativeWrite(
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 5)),
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 5 + 2)), bytes[i * 5 + 4]);
        }

        return result;
    }

    private static byte[] Changes(byte[] input, JsonElement changes)
    {
        var bytes = (byte[])input.Clone();
        foreach (var change in changes.EnumerateArray())
        {
            Hex(change, "hex").CopyTo(bytes, I(change, "offset"));
        }

        return bytes;
    }

    private static void Set(byte[] bytes, int address, byte value)
    {
        var segment = Art.StateSegments.Single(candidate =>
            candidate.Address.HasValue && address >= candidate.Address && address < candidate.Address + candidate.Bytes);
        bytes[segment.Offset + address - segment.Address!.Value] = value;
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1SpriteArtwork.json")));
    }

    private static int I(JsonElement row, string key)
    {
        return row.GetProperty(key).GetInt32();
    }

    private static string S(JsonElement row, string key)
    {
        return row.GetProperty(key).GetString()!;
    }

    private static byte[] Hex(JsonElement row, string key)
    {
        return Convert.FromHexString(S(row, key));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}