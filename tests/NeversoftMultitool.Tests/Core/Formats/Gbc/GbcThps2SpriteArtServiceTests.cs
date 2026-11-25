using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps2SpriteArtService;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtServiceTests(TestPaths paths)
{
    private static readonly int[] ExpectedDecodedBytes = [88, 88, 89, 102, 103, 42];

    [Fact]
    public void All3169OriginalArtRecordsMatchEveryCallStateBufferAndRegisterWrite()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps2SpriteArtService.json");
        var root = golden.RootElement;
        Assert.Equal(GbcThps2SpriteCatalog.SupportedSha256, root.GetProperty("romSha256").GetString());
        var service = Art.Restore(catalog, Bytes(root, "controlTemplateHex"), new byte[512], new byte[2048]);
        var calls = 0;
        foreach (var row in root.GetProperty("records").EnumerateArray())
        {
            calls += Replay(row);
        }

        Assert.Equal(3169, root.GetProperty("records").GetArrayLength());
        Assert.Equal(21141, calls);
        foreach (var row in root.GetProperty("additionalCases").EnumerateArray())
        {
            Replay(row);
        }

        Assert.Equal(4, root.GetProperty("additionalCases").GetArrayLength());
        return;

        int Replay(JsonElement row)
        {
            var control = Bytes(root, "controlTemplateHex");
            Apply(control, row.GetProperty("initialControlChanges"));
            var buffers = row.GetProperty("initialBuffers");
            var output = buffers.TryGetProperty("outputHex", out _) ? Bytes(buffers, "outputHex") : new byte[512];
            var history = buffers.TryGetProperty("historyHex", out _) ? Bytes(buffers, "historyHex") : new byte[2048];
            service.RestoreNativeState(control, output, history);
            Assert.Equal(row.GetProperty("initialStateSha256").GetString(), StateHash(service.CaptureState()));
            var ordinal = 0;
            foreach (var call in row.GetProperty("calls").EnumerateArray())
            {
                var result = Invoke(service, call.GetProperty("entry").GetInt32(), row.GetProperty("frame").GetByte(),
                    row.GetProperty("mode").GetByte());
                Equal(call, control, result);
                Assert.Equal((ulong)++ordinal, result.State.OperationOrdinal);
            }

            Assert.Equal(Bytes(row, "finalControlHex"), service.CaptureState().NativeControl);
            return ordinal;
        }
    }

    [Fact]
    public void OriginalBusyMasksAndDecoderBeforeQueueGatesMatchAll54BoundaryCases()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps2SpriteArtService.json");
        var root = golden.RootElement;
        var service = Art.Restore(catalog, Bytes(root, "controlTemplateHex"), new byte[512], new byte[2048]);
        var completedWithinThreeBytes = 0;
        foreach (var row in root.GetProperty("boundaryCases").EnumerateArray())
        {
            var control = Bytes(root, "controlTemplateHex");
            Apply(control, row.GetProperty("initialControlChanges"));
            service.RestoreNativeState(control, new byte[512], new byte[2048]);
            var index = 0;
            foreach (var call in row.GetProperty("calls").EnumerateArray())
            {
                if (row.TryGetProperty("interventions", out var interventions))
                {
                    foreach (var edit in interventions.EnumerateArray()
                                 .Where(edit => edit.GetProperty("beforeCall").GetInt32() == index))
                    {
                        control[61 + edit.GetProperty("address").GetInt32() - 0xC02F] =
                            edit.GetProperty("value").GetByte();
                        var snapshot = service.CaptureState();
                        service.RestoreNativeState(control, snapshot.CopyOutput(), snapshot.CopyHistory(),
                            snapshot.OperationOrdinal);
                    }
                }

                GbcThps2SpriteArtService.OperationResult result;
                if (control[40] == 2 && control[43] == 0 &&
                    (control[Q(0xC03A)] | control[Q(0xC056)] | control[Q(0xC02F)]) == 0)
                {
                    result = service.ServiceArt(new GbcThps2SpriteArtService.ExecutionBounds(3), TestContext.Current.CancellationToken);
                    Assert.Equal(3, result.SourceBytes);
                    completedWithinThreeBytes++;
                }
                else
                {
                    result = Invoke(service, call.GetProperty("entry").GetInt32(), 0, 0);
                }

                Equal(call, control, result);
                index++;
            }

            Assert.Equal(Bytes(row, "finalControlHex"), service.CaptureState().NativeControl);
        }

        Assert.Equal(54, root.GetProperty("boundaryCases").GetArrayLength());
        Assert.Equal(3, completedWithinThreeBytes);
    }

    [Fact]
    public void Retained29NativeDecoderSnapshotsAndTwoNativeUploadEndpointsMatchTheirObservedScope()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps2SpriteArtNative.json");
        var root = golden.RootElement;
        var count = 0;
        Art? service = null;
        foreach (var request in root.GetProperty("progress").GetProperty("requests").EnumerateArray())
        {
            // Only18 pre-write seed bytes were established as native zero.
            // These explicit portable buffers are not native buffer claims.
            if (service is null)
            {
                service = Art.Restore(catalog, Bytes(request, "initialControlHex"), new byte[512], new byte[2048]);
            }
            else
            {
                service.RestoreNativeState(Bytes(request, "initialControlHex"), new byte[512], new byte[2048]);
            }

            foreach (var observation in request.GetProperty("observed").EnumerateArray())
            {
                var snapshot = service.ServiceArt(token: TestContext.Current.CancellationToken).State;
                Assert.Equal(Bytes(observation, "decoderHex"), snapshot.CopyNativeControl().AsSpan(43, 17).ToArray());
                Assert.Equal(Bytes(observation, "requestHex"), snapshot.CopyNativeControl().AsSpan(40, 3).ToArray());
                Assert.Equal(observation.GetProperty("objectKind").GetByte(), snapshot.NativeControl[0]);
                Assert.Equal(observation.GetProperty("objectFrame").GetByte(), snapshot.AppliedFrame);
                count++;
            }
        }

        Assert.Equal(29, count);
        Assert.NotNull(service);
        var endpoint = root.GetProperty("endpoint");
        service.RestoreNativeState(Bytes(endpoint, "initialControlHex"), Bytes(endpoint, "initialOutputHex"),
            Bytes(endpoint, "initialHistoryHex"));
        Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers); // Preserve actual older pending art.
        var before = service.CaptureState();
        var control = before.CopyNativeControl();
        foreach (var edit in endpoint.GetProperty("intervention").GetProperty("writes").EnumerateArray())
        {
            var address = edit.GetProperty("address").GetInt32();
            if (address is >= 0xC3FE and <= 0xC400)
            {
                control[40 + address - 0xC3FE] = edit.GetProperty("value").GetByte();
            }
            else
            {
                Assert.Equal(0xC26D, address); // External actor-update gate, no compact art state.
            }
        }

        service.RestoreNativeState(control, before.CopyOutput(), before.CopyHistory());
        GbcThps2SpriteArtService.Transfer? transfer = null;
        for (var i = 0; i < 16; i++)
        {
            service.ServiceArt(token: TestContext.Current.CancellationToken);
            service.PrepareTransfer(token: TestContext.Current.CancellationToken);
            if ((service.CaptureState().NativeControl[Q(0xC056)] & 4) != 0)
            {
                transfer = Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers);
            }

            if (service.CaptureState().NativeControl[40] == 0)
            {
                break;
            }
        }

        Assert.NotNull(transfer);
        foreach (var expected in endpoint.GetProperty("endpoints").EnumerateArray())
        {
            var snapshot = service.CaptureState();
            Assert.Equal(Bytes(expected, "decoderHex"), snapshot.CopyNativeControl().AsSpan(43, 17).ToArray());
            Assert.Equal(Bytes(expected, "requestHex"), snapshot.CopyNativeControl().AsSpan(40, 3).ToArray());
            Assert.Equal(expected.GetProperty("objectKind").GetByte() & 31, snapshot.NativeControl[0] & 31);
            Assert.Equal(expected.GetProperty("objectFrame").GetByte(), snapshot.AppliedFrame);
            Assert.Equal(Bytes(expected, "outputHex"), snapshot.Output);
            Assert.Equal(Bytes(expected, "historyHex"), snapshot.History);
            Assert.Equal(Bytes(expected, "vramHex"), transfer.Bytes);
        }

        Assert.Equal(2, endpoint.GetProperty("endpoints").GetArrayLength());
    }

    [Fact]
    public void CompleteTokensYieldAndQueuedFrameDoesNotImplySubmittedArtwork()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        service.RequestArt(0, 1, token: TestContext.Current.CancellationToken);
        var decoded = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            var result = service.ServiceArt(token: TestContext.Current.CancellationToken);
            decoded.Add(result.DecodedBytes);
            Assert.Empty(result.Transfers);
            Assert.Equal(i == 5 ? 0 : 0xFE, result.State.AppliedFrame);
        }

        Assert.Equal(ExpectedDecodedBytes, decoded);
        var queued = service.CaptureState();
        Assert.Equal(1, queued.NativeControl[Q(0xC03A)]);
        Assert.Empty(queued.SubmittedOwnership.Aliases);
        var finalCursorAndFlags = queued.CopyNativeControl();
        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        var submitted = Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers);
        Assert.Equal(catalog.Contexts[1].Frames[0].Art.DecodedSha256, submitted.Sha256);
        Assert.Equal(finalCursorAndFlags.AsSpan(43, 17).ToArray(),
            service.CaptureState().CopyNativeControl().AsSpan(43, 17).ToArray());
        Assert.Equal(0xA5, service.CaptureState().NativeControl[48]);
    }

    [Fact]
    public void ANewRequestDoesNotRelabelOlderPreparedArtAndNativeRestoreRetainsAmbiguity()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        service.RequestArt(0, 0, token: TestContext.Current.CancellationToken);
        service.ServiceArt(token: TestContext.Current.CancellationToken);
        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        var old = service.CaptureState();
        service.RequestArt(1, 0, token: TestContext.Current.CancellationToken);
        var transfer = Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers);
        Assert.All(transfer.SourceOwnership.Aliases, identity => Assert.Equal(0, identity.FrameIndex));
        Assert.Equal(1, service.CaptureState().RequestedFrame);
        Assert.Equal(catalog.Contexts[0].Frames[0].Art.DecodedSha256, transfer.Sha256);
        service = Fresh(catalog);
        service.RequestArt(0, 1, token: TestContext.Current.CancellationToken);
        for (var i = 0; i < 6; i++)
        {
            service.ServiceArt(token: TestContext.Current.CancellationToken);
        }

        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        var known = service.CaptureState();
        Assert.Single(known.PreparedOwnership.Aliases);
        var retained = Art.Restore(catalog, known);
        Assert.Single(Assert.Single(retained.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers).SourceOwnership.Aliases);
        service.RestoreNativeState(known.CopyNativeControl(), known.CopyOutput(), known.CopyHistory());
        Assert.Empty(Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers).SourceOwnership.Aliases);
        // A restored raw packet can be bound only to all matching catalog aliases.
        service.RestoreNativeState(old.CopyNativeControl(), old.CopyOutput(), old.CopyHistory());
        var aliases = Assert.Single(service.SubmitTransfer(token: TestContext.Current.CancellationToken).Transfers).SourceOwnership;
        Assert.NotEmpty(aliases.Aliases);
        Assert.All(aliases.Aliases, identity => Assert.Equal(
            catalog.Contexts[identity.ContextIndex].Frames[identity.FrameIndex].Art.StoredSource,
            catalog.Contexts[0].Frames[0].Art.StoredSource));
    }

    [Fact]
    public void ImmutableCapturesAndScriptBoundaryPreserveUnownedStateAndBuffers()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        service.RequestArt(0, 1, token: TestContext.Current.CancellationToken);
        service.ServiceArt(token: TestContext.Current.CancellationToken);
        var snapshot = service.CaptureState();
        var hash = StateHash(snapshot);
        var control = snapshot.CopyNativeControl();
        var output = snapshot.CopyOutput();
        var history = snapshot.CopyHistory();
        service.RestoreNativeState(control, output, history, 23);
        control[0] ^= 255;
        output[0] ^= 255;
        history[0] ^= 255;
        Assert.Equal(hash, StateHash(service.CaptureState()));
        Assert.Equal(hash, StateHash(snapshot));
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeControl)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.Output)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.History)[0] = 0);
        var script = snapshot.CopyScriptContract();
        script[4] = 37;
        script[39] = 1;
        script[40] = 1;
        script[42] = 0;
        service.ApplyScriptState(script);
        script[4] = 99;
        var after = service.CaptureState();
        Assert.Equal(37, after.AppliedFrame);
        Assert.Equal(1, after.RequestedFrame);
        Assert.Equal(0, after.DecoderPhase);
        Assert.Equal(snapshot.NativeControl.Skip(44), after.NativeControl.Skip(44));
        Assert.Equal(snapshot.Output, after.Output);
        Assert.Equal(snapshot.History, after.History);
        Assert.Equal(23UL, after.OperationOrdinal);
    }

    [Fact]
    public void InvalidSourcesForeignWorkBudgetsCancellationAndOrdinalOverflowRollBack()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        service.RequestArt(0, 1, token: TestContext.Current.CancellationToken);
        Reject<InvalidDataException>(() => service.ServiceArt(new GbcThps2SpriteArtService.ExecutionBounds(8)));
        Reject<InvalidDataException>(() =>
            service.ServiceArt(new GbcThps2SpriteArtService.ExecutionBounds(MaxDecodedBytes: 1)));
        Reject<InvalidDataException>(() =>
            service.ServiceArt(new GbcThps2SpriteArtService.ExecutionBounds(MaxRegisterWrites: 1)));
        Reject<OperationCanceledException>(() => service.ServiceArt(token: new CancellationToken(true)));
        Reject<InvalidDataException>(() => service.RequestArt(255, 1));
        Reject<InvalidDataException>(() => service.RequestArt(0, 4));
        Reject<ArgumentOutOfRangeException>(() => service.ServiceArt(new GbcThps2SpriteArtService.ExecutionBounds(0)));
        Reject<ArgumentException>(() => service.RestoreNativeState(new byte[115], new byte[512], new byte[2048]));
        Reject<InvalidDataException>(() => service.RestoreNativeState(service.CaptureState().CopyNativeControl(),
            new byte[512], new byte[2048], cgbMode: 0));
        Reject<InvalidDataException>(() => service.SubmitTransfer());
        service.ServiceArt(token: TestContext.Current.CancellationToken);
        var snapshot = service.CaptureState();
        var control = snapshot.CopyNativeControl();
        control[53] = control[54] = 0;
        service.RestoreNativeState(control, snapshot.CopyOutput(), snapshot.CopyHistory());
        Reject<InvalidDataException>(() => service.ServiceArt());
        service = Fresh(catalog);
        control = service.CaptureState().CopyNativeControl();
        control[Q(0xC02F)] = 1;
        service.RestoreNativeState(control, new byte[512], new byte[2048]);
        Reject<InvalidDataException>(() => service.PrepareTransfer());
        control[Q(0xC02F)] = 0;
        control[Q(0xC03A)] = 1;
        control[Q(0xC03B)] = 1;
        service.RestoreNativeState(control, new byte[512], new byte[2048]);
        Reject<InvalidDataException>(() => service.PrepareTransfer());
        service = Fresh(catalog);
        service.RequestArt(0, 0, token: TestContext.Current.CancellationToken);
        service.ServiceArt(token: TestContext.Current.CancellationToken);
        service.PrepareTransfer(token: TestContext.Current.CancellationToken);
        snapshot = service.CaptureState();
        control = snapshot.CopyNativeControl();
        control[Q(0xC056)] |= 1;
        service.RestoreNativeState(control, snapshot.CopyOutput(), snapshot.CopyHistory());
        Reject<InvalidDataException>(() => service.SubmitTransfer());
        service.RestoreNativeState(snapshot.CopyNativeControl(), snapshot.CopyOutput(), snapshot.CopyHistory(),
            ulong.MaxValue);
        Reject<OverflowException>(() => service.SubmitTransfer());
        return;

        void Reject<T>([JetBrains.Annotations.InstantHandle] Action action) where T : Exception
        {
            var before = service.CaptureState();
            Assert.Throws<T>(action);
            var after = service.CaptureState();
            Assert.Equal(StateHash(before), StateHash(after));
            Assert.Equal(before.OperationOrdinal, after.OperationOrdinal);
            Assert.Equal(before.OutputOwnership, after.OutputOwnership);
            Assert.Equal(before.PreparedOwnership, after.PreparedOwnership);
            Assert.Equal(before.QueuedOwnership, after.QueuedOwnership);
            Assert.Equal(before.SubmittedOwnership, after.SubmittedOwnership);
        }
    }

    private static Art.OperationResult Invoke(Art service, int entry, byte frame, byte mode)
    {
        return entry switch
        {
            0x24CA => service.RequestArt(frame, mode, GbcThps2SpriteArtService.RequestPolicy.Relaxed),
            0x24CE => service.RequestArt(frame, mode),
            0x2502 => service.ServiceArt(),
            0x0680 => service.PrepareTransfer(),
            0x0358 => service.SubmitTransfer(),
            _ => throw new InvalidDataException($"Unexpected fixture source entry{entry:X4}")
        };
    }

    private static void Equal(JsonElement call, byte[] control, Art.OperationResult actual)
    {
        Apply(control, call.GetProperty("controlChanges"));
        Assert.Equal(control, actual.State.NativeControl);
        Assert.Equal(call.GetProperty("stateSha256").GetString(), StateHash(actual.State));
        Assert.Equal(
            call.GetProperty("registerWrites").EnumerateArray().Select(row =>
                string.Join(",", row.EnumerateArray().Select(value => value.GetInt32()))),
            actual.RegisterWrites.Select(row =>
                $"{row.InstructionAddress},{row.Register},{row.Value},{row.RomBank},{row.WramBank},{row.VramBank}"));
        var transfers = call.GetProperty("transfers");
        Assert.Equal(transfers.GetArrayLength(), actual.Transfers.Count);
        for (var i = 0; i < actual.Transfers.Count; i++)
        {
            var expected = transfers[i];
            var item = actual.Transfers[i];
            Assert.Equal(expected.GetProperty("pc").GetUInt16(), item.InstructionAddress);
            Assert.Equal(expected.GetProperty("source").GetUInt16(), item.SourceAddress);
            Assert.Equal(expected.GetProperty("destination").GetUInt16(), item.DestinationAddress);
            Assert.Equal(expected.GetProperty("bytes").GetInt32(), item.Bytes.Count);
            Assert.Equal(expected.GetProperty("romBank").GetByte(), item.RomBank);
            Assert.Equal(expected.GetProperty("wramBank").GetByte(), item.WramBank);
            Assert.Equal(expected.GetProperty("vramBank").GetByte(), item.VramBank);
            Assert.Equal(expected.GetProperty("sha256").GetString(), item.Sha256);
        }

        if (call.TryGetProperty("returnA", out var a))
        {
            Assert.Equal(a.GetByte(), actual.ReturnA);
            Assert.Equal(call.GetProperty("returnFlags").GetByte(), actual.ReturnFlags);
        }

        if (call.TryGetProperty("decoderHex", out _))
        {
            Assert.Equal(Bytes(call, "decoderHex"), actual.State.CopyNativeControl().AsSpan(43, 17).ToArray());
            Assert.Equal(call.GetProperty("outputSha256").GetString(), Hash(actual.State.CopyOutput()));
            Assert.Equal(call.GetProperty("historySha256").GetString(), Hash(actual.State.CopyHistory()));
        }

        if (call.TryGetProperty("buffers", out var buffers))
        {
            Assert.Equal(Bytes(buffers, "outputHex"), actual.State.Output);
            Assert.Equal(Bytes(buffers, "historyHex"), actual.State.History);
        }
    }

    private Art Fresh(GbcThps2SpriteCatalog catalog)
    {
        using var golden = Golden("GbcThps2SpriteArtService.json");
        return Art.Restore(catalog, Bytes(golden.RootElement, "controlTemplateHex"), new byte[512], new byte[2048]);
    }

    private GbcThps2SpriteCatalog Catalog()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return GbcThps2SpriteCatalog.Load(File.ReadAllBytes(path));
    }

    private JsonDocument Golden(string name)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    }

    private string OriginalFixtureHash(string name)
    {
        // The reference reports recorded UTF-8 JSON with CRLF before Git normalized the fixtures.
        var utf8 = new UTF8Encoding(false, true);
        var text = utf8.GetString(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
        var crlf = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        return Hash(utf8.GetBytes(crlf));
    }

    private static void Apply(byte[] control, JsonElement changes)
    {
        foreach (var change in changes.EnumerateArray())
        {
            control[change[0].GetInt32()] = change[1].GetByte();
        }
    }

    private static byte[] Bytes(JsonElement row, string name)
    {
        return Convert.FromHexString(row.GetProperty(name).GetString()!);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string StateHash(GbcThps2SpriteArtService.Snapshot snapshot)
    {
        return Hash([.. snapshot.NativeControl, .. snapshot.Output, .. snapshot.History]);
    }

    private static int Q(int address)
    {
        return 61 + address - 0xC02F;
    }
}
