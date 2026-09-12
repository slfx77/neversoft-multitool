using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Oam = NeversoftMultitool.Core.Formats.Gbc.GbcThps2OamAssembler;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2OamAssemblerTests(TestPaths paths)
{
    [Fact]
    public void All5392OriginalCallsMatchContractOrderedWritesAndEveryPieceVisit()
    {
        using var golden = Golden("GbcThps2Oam.json");
        var root = golden.RootElement;
        Assert.Equal(GbcThps2SpriteCatalog.SupportedSha256, root.GetProperty("romSha256").GetString());
        Assert.Equal(Oam.NativeAddresses, root.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetInt32()));
        var baseline = Bytes(root, "baseContractHex");
        var service = Oam.Restore(Catalog(), new byte[8192], new byte[5]);
        var calls = 0;
        var writes = 0;
        var pieces = 0;
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var contract = (byte[])baseline.Clone();
            Apply(contract, row.GetProperty("initialChanges"));
            var wram = Enumerable.Range(0, 8192).Select(index => (byte)(index * 37 + 11)).ToArray();
            var hram = new byte[5];
            if (row.GetProperty("runtimeFrameHex").ValueKind == JsonValueKind.String)
            {
                Bytes(row, "runtimeFrameHex").CopyTo(wram, 0x402);
            }

            Overlay(contract, wram, hram);
            var expectedWram = (byte[])wram.Clone();
            var expectedHram = (byte[])hram.Clone();
            service.RestoreNativeState(wram, hram);
            var options = row.GetProperty("options");
            var cursor = options.TryGetProperty("cursor", out var c) ? c.GetUInt16() : (ushort)0xDE00;
            var result = options.TryGetProperty("entry", out _)
                ? service.DrawObject(0xC800, cursor, token: TestContext.Current.CancellationToken)
                : service.AdvanceCall(cursor, token: TestContext.Current.CancellationToken);
            Apply(contract, row.GetProperty("expectedChanges"));
            Overlay(contract, expectedWram, expectedHram);
            Assert.Equal(contract, result.State.CopyNativeContract());
            Assert.Equal(row.GetProperty("expectedSha256").GetString(), result.State.NativeContractSha256);
            Assert.Equal(expectedWram, result.State.CopyWram());
            Assert.Equal(expectedHram, result.State.CopyHram());
            Assert.Equal(row.GetProperty("objectVisits").EnumerateArray().Select(value => value.GetUInt16()), result.ObjectVisits);
            Assert.Equal(row.GetProperty("pieceVisits").EnumerateArray().Select(value => value.GetUInt16()), result.PieceVisits);
            Assert.Equal(row.GetProperty("orderedWrites").EnumerateArray().Select(value =>
                new Oam.ByteWrite(value[0].GetUInt16(), value[1].GetUInt16(), value[2].GetByte())), result.OrderedWrites);
            Assert.Equal(1UL, result.State.OperationOrdinal);
            calls++;
            writes += result.OrderedWrites.Count;
            pieces += result.PieceVisits.Count;
        }

        Assert.Equal(5392, calls);
        Assert.Equal(741458, writes);
        Assert.Equal(82973, pieces);
    }

    [Fact]
    public void SixRetainedPostCameraHelperCallsMatchCurrentShadowContract()
    {
        using var golden = Golden("GbcSpritePlane.json");
        var service = Oam.Restore(Catalog(), new byte[8192], new byte[5]);
        var calls = 0;
        foreach (var capture in golden.RootElement.GetProperty("native").EnumerateArray())
        {
            foreach (var row in capture.GetProperty("helperCalls").EnumerateArray())
            {
                var wram = new byte[8192];
                var hram = new byte[5];
                Overlay(Bytes(row, "inputContractHex"), wram, hram);
                service.RestoreNativeState(wram, hram);
                var result = service.DrawObject(row.GetProperty("objectAddress").GetUInt16(),
                    row.GetProperty("cursor").GetUInt16(), token: TestContext.Current.CancellationToken);
                Assert.Equal(Bytes(row, "outputContractHex"), result.State.CopyNativeContract());
                Assert.Equal(row.GetProperty("orderedWrites").EnumerateArray().Select(value =>
                    new Oam.ByteWrite(value[0].GetUInt16(), value[1].GetUInt16(), value[2].GetByte())), result.OrderedWrites);
                calls++;
            }
        }

        Assert.Equal(6, calls);
    }

    [Fact]
    public void SecondaryResetPreservesStaleTailAndReplacesOnlyTouchedOwners()
    {
        using var golden = Golden("GbcThps2Oam.json");
        var contract = Bytes(golden.RootElement, "baseContractHex");
        var row = golden.RootElement.GetProperty("cases").EnumerateArray()
            .Single(value => value.GetProperty("name").GetString() == "groups-1-1-1");
        Apply(contract, row.GetProperty("initialChanges"));
        var wram = new byte[8192];
        var hram = new byte[5];
        Overlay(contract, wram, hram);
        var service = Oam.Restore(Catalog(), wram, hram, 7);
        var result = service.AdvanceCall();
        Assert.Equal(8, result.State.RemainingPieces);
        Assert.Equal(0xDE40, result.PieceCursor);
        Assert.Equal(7, result.State.WramBank);
        Assert.Equal(32, result.EmittedPieces.Count);
        Assert.All(result.State.OamOwners.Take(16), owner => Assert.Equal(0xCB0C, owner!.ObjectAddress));
        Assert.All(result.State.OamOwners.Skip(16), owner => Assert.Null(owner));
        var actual = result.State.CopyOam();
        Assert.Equal(wram.AsSpan(0x1E60, 64).ToArray(), actual.AsSpan(96, 64).ToArray());
        for (var index = 16; index < 24; index++)
        {
            Assert.Equal(0xF0, actual[index * 4]);
        }

        var snapshot = service.CaptureState();
        var copied = snapshot.CopyWram();
        copied[0x1E00] ^= 255;
        Assert.NotEqual(copied[0x1E00], snapshot.NativeWram[0x1E00]);
        var restored = Oam.Restore(Catalog(), snapshot);
        Assert.Equal(snapshot.OamOwners, restored.CaptureState().OamOwners);
        restored.RestoreNativeState(snapshot.CopyWram(), snapshot.CopyHram(), 7);
        Assert.All(restored.CaptureState().OamOwners, owner => Assert.Null(owner));
        Assert.Equal(snapshot.CopyOam(), restored.CaptureState().CopyOam());
    }

    [Fact]
    public void InvalidSelectorsCursorsBudgetsAndCancellationNeverCommitPartialState()
    {
        using var golden = Golden("GbcThps2Oam.json");
        var contract = Bytes(golden.RootElement, "baseContractHex");
        var row = golden.RootElement.GetProperty("cases").EnumerateArray()
            .Single(value => value.GetProperty("name").GetString() == "source-02-000-00");
        Apply(contract, row.GetProperty("initialChanges"));
        var wram = new byte[8192];
        var hram = new byte[5];
        Overlay(contract, wram, hram);
        var catalog = Catalog();
        var service = Oam.Restore(catalog, wram, hram);
        var initial = service.CaptureState();
        Assert.Throws<InvalidDataException>(() => service.AdvanceCall(bounds: new(1)));
        Assert.Throws<InvalidDataException>(() => service.AdvanceCall(bounds: new(MaximumWrites: 1)));
        Assert.Throws<OperationCanceledException>(() => service.AdvanceCall(token: new(true)));
        Assert.Equal(initial.CopyNativeContract(), service.CaptureState().CopyNativeContract());
        Assert.Equal(0UL, service.CaptureState().OperationOrdinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => service.DrawObject(0xC801));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.AdvanceCall(bounds: new(0)));
        Assert.Throws<ArgumentException>(() => Oam.Restore(catalog, wram, hram, 0));

        foreach (var kind in new byte[] { 0x5F, 0x40 })
        {
            var invalid = (byte[])wram.Clone();
            invalid[0x800] = kind;
            invalid[0x804] = 127;
            service.RestoreNativeState(invalid, hram);
            Assert.Throws<InvalidDataException>(() => service.AdvanceCall());
            Assert.Equal(invalid, service.CaptureState().CopyWram());
        }

        wram[0x26] = wram[0x27] = 0;
        service.RestoreNativeState(wram, hram);
        Assert.Throws<InvalidDataException>(() => service.AdvanceCall(0xDE04));
        Assert.Equal(wram, service.CaptureState().CopyWram());
        wram[0x25] = 0;
        service.RestoreNativeState(wram, hram);
        Assert.Equal(0x1234, service.AdvanceCall(0x1234).PieceCursor);
        Assert.Equal(wram, service.CaptureState().CopyWram());
        hram[0] = 0;
        service.RestoreNativeState(wram, hram);
        Assert.Throws<InvalidDataException>(() => service.DrawObject(0xC800));
        service.RestoreNativeState(wram, hram, operationOrdinal: ulong.MaxValue);
        Assert.Throws<OverflowException>(() => service.AdvanceCall());
        Assert.Equal(ulong.MaxValue, service.CaptureState().OperationOrdinal);
    }

    private GbcThps2SpriteCatalog Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return GbcThps2SpriteCatalog.Load(File.ReadAllBytes(path));
    }

    private JsonDocument Golden(string name) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    private static byte[] Bytes(JsonElement row, string property) => Convert.FromHexString(row.GetProperty(property).GetString()!);
    private static void Apply(byte[] data, JsonElement changes)
    {
        foreach (var change in changes.EnumerateArray())
        {
            data[change[0].GetInt32()] = change[1].GetByte();
        }
    }

    private static void Overlay(byte[] contract, byte[] wram, byte[] hram)
    {
        for (var index = 0; index < contract.Length; index++)
        {
            var address = Oam.NativeAddresses[index];
            if (address >= 0xFFFA)
            {
                hram[address - 0xFFFA] = contract[index];
            }
            else
            {
                wram[address - 0xC000] = contract[index];
            }
        }
    }
}
