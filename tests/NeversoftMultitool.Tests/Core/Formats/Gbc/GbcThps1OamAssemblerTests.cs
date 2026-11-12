using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Oam = NeversoftMultitool.Core.Formats.Gbc.GbcThps1OamAssembler;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1OamAssemblerTests(TestPaths paths)
{
    [Fact]
    public void All599OriginalCallsMatchNativeStateOrderedWritesSourcePiecesAndActualReturnOutcomes()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps1OamRuntime.json");
        var root = golden.RootElement;
        var seed = Hex(root, "seedControlHex");
        Assert.Equal(1186, Oam.NativeControlBytes);
        Assert.Equal(22, I(root, "nativeCalls"));
        Assert.Equal(577, I(root, "sourceCases"));
        Assert.Equal(629315, I(root, "originalInstructions"));
        var offset = 0;
        foreach (var (segment, index) in Oam.StateSegments.Select((value, index) => (value, index)))
        {
            var expected = root.GetProperty("segments")[index];
            Assert.Equal(S(expected, "name"), segment.Name);
            Assert.Equal(I(expected, "address"), segment.Address);
            Assert.Equal(I(expected, "bytes"), segment.Bytes);
            Assert.Equal(offset, segment.Offset);
            offset += segment.Bytes;
        }

        Assert.Equal(1186, offset);
        var count = 0;
        var abnormal = 0;
        var instructions = 0;
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var before = Changes(seed, row.GetProperty("beforeChangesFromSeed"));
            var expected = Changes(before, row.GetProperty("nativeChanges"));
            Assert.Equal(S(row, "beforeSha256"), Hash(before));
            Assert.Equal(S(row, "afterSha256"), Hash(expected));
            var result = Oam.Assemble(catalog, before, token: TestContext.Current.CancellationToken);
            Assert.Equal(expected, result.State.CopyNativeControl());
            Assert.Equal(S(row, "beforeSha256"), Hash(before));
            var writes = Hex(row, "originalContractWritesHex");
            Assert.Equal(0, writes.Length % 5);
            Assert.Equal(writes.Length / 5, result.NativeWrites.Count);
            for (var index = 0; index < result.NativeWrites.Count; index++)
            {
                var write = result.NativeWrites[index];
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(writes.AsSpan(index * 5)), write.InstructionAddress);
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(writes.AsSpan(index * 5 + 2)), write.Address);
                Assert.Equal(writes[index * 5 + 4], write.Value);
            }

            Assert.Equal(I(row.GetProperty("afterRegisters"), "PC"), result.NativeReturnAddress);
            Assert.Equal(I(row.GetProperty("afterRegisters"), "SP") - I(row.GetProperty("beforeRegisters"), "SP"),
                result.StackPointerDelta);
            Assert.Equal(S(row, "outcome") == "returnedToCaller"
                ? Oam.AssemblyOutcome.ReturnedToCaller
                : Oam.AssemblyOutcome.FirstPoolCapacityReturnsThroughSavedC027, result.Outcome);
            abnormal += result.Outcome == Oam.AssemblyOutcome.ReturnedToCaller ? 0 : 1;
            var expectedFrames = row.GetProperty("objects");
            Assert.Equal(expectedFrames.GetArrayLength(), result.Frames.Count);
            var sourceBytes = 0;
            foreach (var (frame, index) in result.Frames.Select((value, index) => (value, index)))
            {
                var visit = expectedFrames[index];
                var reference = root.GetProperty("frameReferences")[I(visit, "frameIndex")];
                Assert.Equal(I(visit, "address"), frame.ObjectAddress);
                Assert.Equal(I(visit, "firstOamIndex"), frame.FirstOamIndex);
                Assert.Equal(I(visit, "remaining"), frame.RemainingSlotsAtEntry);
                Assert.Equal(I(reference, "group"), frame.GroupIndex);
                Assert.Equal(I(reference, "selector"), frame.Frame.Index);
                CheckSource(reference.GetProperty("framePointer"), frame.Frame.Pointer);
                CheckSource(reference.GetProperty("source"), frame.Frame.Template.Source);
                Assert.Equal(Hex(reference, "hex"), catalog.ReadSource(frame.Frame.Template.Source));
                sourceBytes += 4 + I(reference.GetProperty("source"), "bytes");
            }

            Assert.Equal(sourceBytes, result.SourceRecordBytes);
            var expectedPieces = row.GetProperty("pieces");
            Assert.Equal(expectedPieces.GetArrayLength(), result.Pieces.Count);
            Assert.Equal(result.Pieces.Count == 40, result.CapacityExhausted);
            foreach (var (piece, index) in result.Pieces.Select((value, index) => (value, index)))
            {
                var reference = expectedPieces[index];
                Assert.Equal(I(reference, "objectAddress"), piece.ObjectAddress);
                Assert.Equal(I(reference, "sourceAddress"), piece.SourceAddress);
                Assert.Equal(I(reference, "destinationAddress"), piece.DestinationAddress);
                Assert.Equal(index, piece.OamIndex);
                Assert.Equal(expected.AsSpan(1021 + index * 4, 4).ToArray(),
                    new[] { piece.Y, piece.X, piece.Tile, piece.Attributes });
                Assert.Equal(piece.FrameSource.RomOffset + 1 + piece.PieceIndex * 5, piece.SourceRomOffset);
            }

            instructions += I(row, "originalInstructions");
            count++;
        }

        Assert.Equal(599, count);
        Assert.Equal(3, abnormal);
        Assert.Equal(629315, instructions);
    }

    [Fact]
    public void All22NativeDisplaysAndEightMixedUploadOrdersMatchPhysicalVramSpritePlanes()
    {
        using var golden = Golden("GbcThps1OamPixels.json");
        var root = golden.RootElement;
        var seed = Hex(root, "vramSeedHex");
        Assert.Equal(22, I(root, "nativeCases"));
        Assert.Equal(8, I(root, "mixedCases"));
        var nativePixels = 0;
        var mixedPixels = 0;
        var count = 0;
        var mixedHashes = new HashSet<string>();
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var oam = Hex(row, "oamHex");
            var vram = Changes(seed, row.GetProperty("vramChangesFromSeed"));
            var palette = Hex(row, "paletteHex");
            Assert.Equal(S(row, "vramSha256"), Hash(vram));
            var expected = row.GetProperty("expected");
            var pixels = SparsePixels(expected);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(pixels));
            using var image = GbcRasterOracle.Image(Oam.RenderOam(oam, vram, palette, TestContext.Current.CancellationToken));
            Assert.Equal(160, image.Width);
            Assert.Equal(144, image.Height);
            var actual = new byte[160 * 144 * 4];
            image.CopyPixelDataTo(actual);
            Assert.Equal(pixels, actual);
            Array.Fill(oam, (byte)0);
            Array.Fill(vram, (byte)0);
            Array.Fill(palette, (byte)0);
            image.CopyPixelDataTo(actual);
            Assert.Equal(pixels, actual);
            if (S(row, "kind") == "nativeDisplay")
            {
                Assert.InRange(I(expected, "maximumScanlineCandidates"), 1, 8);
                nativePixels += I(expected, "opaquePixels");
            }
            else
            {
                mixedPixels += I(expected, "opaquePixels");
                mixedHashes.Add(S(expected, "rgbaSha256"));
            }

            count++;
        }

        Assert.Equal(30, count);
        Assert.Equal(13224, nativePixels);
        Assert.Equal(4308, mixedPixels);
        Assert.Equal(8, mixedHashes.Count);
    }

    [Fact]
    public void FirstAndSecondPoolCapacityRetainDifferentOriginalReturnAndCameraBoundaries()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps1OamRuntime.json");
        var root = golden.RootElement;
        foreach (var name in new[] { "first_pool_exact40", "first_pool_over40", "capacity_skips_later_camera" })
        {
            var row = Find(root, name);
            var before = Input(root, row);
            var result = Oam.Assemble(catalog, before, token: TestContext.Current.CancellationToken);
            Assert.Equal(Oam.AssemblyOutcome.FirstPoolCapacityReturnsThroughSavedC027, result.Outcome);
            Assert.Equal(0xC027, result.NativeReturnAddress);
            Assert.Equal(-2, result.StackPointerDelta);
            Assert.Equal(40, result.Pieces.Count);
            Assert.Equal(0, result.State.RawRemainingSlots);
            if (name == "capacity_skips_later_camera")
            {
                Assert.Equal(5, result.ObjectVisits);
                Assert.Equal(before.AsSpan(5 * 35, 35).ToArray(), result.State.CopyObject(0xC8AF));
            }
        }

        foreach (var name in new[] { "second_pool_over40", "first_then_second_over40" })
        {
            var result = Oam.Assemble(catalog, Input(root, Find(root, name)), token: TestContext.Current.CancellationToken);
            Assert.Equal(Oam.AssemblyOutcome.ReturnedToCaller, result.Outcome);
            Assert.Equal(0x02FE, result.NativeReturnAddress);
            Assert.Equal(0, result.StackPointerDelta);
            Assert.Equal(40, result.Pieces.Count);
        }

        var disabled = Input(root, Find(root, "gates_0_1_1"));
        disabled[1018] = 0; // Original master gate returns before reading the hardware discriminator.
        var idle = Oam.Assemble(catalog, disabled);
        Assert.Equal(disabled, idle.State.CopyNativeControl());
        Assert.Empty(idle.NativeWrites);
        Assert.Empty(idle.Pieces);
        Assert.Equal(0, idle.ObjectVisits);
    }

    [Fact]
    public void WorkBoundsInvalidSourcesAndCancellationRetainInputsAndImmutableSnapshots()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps1OamRuntime.json");
        var root = golden.RootElement;
        var input = Input(root, Find(root, "template19_slot0_flip00_y72_x88"));
        var original = (byte[])input.Clone();
        var result = Oam.Assemble(catalog, input, token: TestContext.Current.CancellationToken);
        var exact = new Oam.ExecutionBounds(result.ObjectVisits, result.PieceRecords, result.SourceRecordBytes,
            result.NativeWrites.Count);
        Assert.Equal(result.State.CopyNativeControl(), Oam.Assemble(catalog, input, exact).State.CopyNativeControl());
        foreach (var bounds in new[]
                 {
                     exact with { MaxObjectVisits = exact.MaxObjectVisits - 1 },
                     exact with { MaxPieceRecords = exact.MaxPieceRecords - 1 },
                     exact with { MaxSourceRecordBytes = exact.MaxSourceRecordBytes - 1 },
                     exact with { MaxWrites = exact.MaxWrites - 1 }
                 })
        {
            Assert.Throws<InvalidDataException>(() => Oam.Assemble(catalog, input, bounds));
            Assert.Equal(original, input);
        }

        foreach (var group in new byte[] { 8, 15 })
        {
            var invalid = (byte[])input.Clone();
            invalid[0] = (byte)(0xC0 | group);
            Assert.Throws<InvalidDataException>(() => Oam.Assemble(catalog, invalid));
        }

        var invalidFrame = (byte[])input.Clone();
        invalidFrame[0] = 0xC0;
        invalidFrame[3] = 0;
        invalidFrame[4] = 127;
        Assert.Throws<InvalidDataException>(() => Oam.Assemble(catalog, invalidFrame));
        var invalidMode = (byte[])input.Clone();
        invalidMode[1018] = 0;
        Assert.Throws<InvalidDataException>(() => Oam.Assemble(catalog, invalidMode));
        Assert.Throws<ArgumentException>(() => Oam.Assemble(catalog, input.AsSpan(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Oam.Assemble(catalog, input, new Oam.ExecutionBounds(MaxWrites: 513)));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Oam.Assemble(catalog, input, token: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => Oam.RenderOam(new byte[160], new byte[16384], new byte[64], canceled.Token));
        Assert.ThrowsAny<ArgumentException>(() => Oam.RenderOam(new byte[159], new byte[16384], new byte[64]));
        Assert.ThrowsAny<ArgumentException>(() => Oam.RenderOam(new byte[160], new byte[16383], new byte[64]));
        Assert.ThrowsAny<ArgumentException>(() => Oam.RenderOam(new byte[160], new byte[16384], new byte[63]));
        Assert.Equal(original, input);
        var retained = result.State.CopyNativeControl();
        Array.Fill(input, (byte)0);
        Array.Fill(result.State.CopyNativeControl(), (byte)0);
        Array.Fill(result.State.CopyShadowOam(), (byte)0);
        Array.Fill(result.State.CopyObject(0xC800), (byte)0);
        Assert.Equal(retained, result.State.CopyNativeControl());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)result.State.NativeControl)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<Oam.NativeWrite>)result.NativeWrites).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Oam.FrameVisit>)result.Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Oam.EmittedPiece>)result.Pieces).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => result.State.ReadNative(0xC020));
        Assert.Throws<ArgumentOutOfRangeException>(() => result.State.CopyObject(0xC801));
    }

    private GbcThps1SpriteCatalog Catalog()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        return GbcThps1SpriteCatalog.Load(File.ReadAllBytes(path), token: TestContext.Current.CancellationToken);
    }

    private JsonDocument Golden(string name) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    private static JsonElement Find(JsonElement root, string name) => root.GetProperty("cases").EnumerateArray().Single(row => S(row, "name") == name);
    private static byte[] Input(JsonElement root, JsonElement row) => Changes(Hex(root, "seedControlHex"), row.GetProperty("beforeChangesFromSeed"));
    private static int I(JsonElement row, string name) => row.GetProperty(name).GetInt32();
    private static string S(JsonElement row, string name) => row.GetProperty(name).GetString()!;
    private static byte[] Hex(JsonElement row, string name) => Convert.FromHexString(S(row, name));
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Changes(byte[] before, JsonElement changes)
    {
        var result = (byte[])before.Clone();
        foreach (var change in changes.EnumerateArray())
        {
            Hex(change, "hex").CopyTo(result, I(change, "offset"));
        }

        return result;
    }

    private static byte[] SparsePixels(JsonElement row)
    {
        var bytes = Hex(row, "sparseRgbaHex");
        Assert.Equal(I(row, "opaquePixels") * 6, bytes.Length);
        var result = new byte[160 * 144 * 4];
        for (var at = 0; at < bytes.Length; at += 6)
        {
            var pixel = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
            bytes.AsSpan(at + 2, 4).CopyTo(result.AsSpan(pixel * 4, 4));
        }

        return result;
    }

    private static void CheckSource(JsonElement expected, GbcThps1SpriteCatalog.Source actual)
    {
        Assert.Equal(I(expected, "bank"), actual.Bank);
        Assert.Equal(I(expected, "address"), actual.Address);
        Assert.Equal(I(expected, "romOffset"), actual.RomOffset);
        Assert.Equal(I(expected, "bytes"), actual.Bytes);
        Assert.Equal(S(expected, "sha256"), actual.Sha256);
    }
}
