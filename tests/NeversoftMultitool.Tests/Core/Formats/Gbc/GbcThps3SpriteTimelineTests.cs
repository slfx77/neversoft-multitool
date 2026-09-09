using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3SpriteTimelineTests(TestPaths paths)
{
    [Fact]
    public void CompleteClipAndSelectorInventoryMatchesIndependentSourceCensus()
    {
        var catalog = LoadCatalog();
        using var golden = LoadGolden("GbcThps3SpriteClips.json");
        var root = golden.RootElement;
        Assert.Equal(root.GetProperty("romSha256").GetString(), catalog.RomSha256);
        Assert.Equal(717, catalog.Clips.Count);
        Assert.Equal(5000, catalog.Clips.Sum(clip => clip.FrameCount));
        Assert.Equal(52, catalog.Clips.Count(clip => clip.Loop));
        Assert.Equal(179, catalog.SelectorTables.Count);
        Assert.Equal(9, catalog.Roots.Count);
        Assert.Equal(14, catalog.PhaseDescriptors.Count);
        Assert.Equal(2, catalog.SpeedOrientationTables.Count);
        foreach (var expected in root.GetProperty("clips").EnumerateArray())
        {
            var clip = catalog.GetClip(expected.GetProperty("address").GetUInt16());
            AssertSource(expected, clip.Source, catalog);
            Assert.Equal(expected.GetProperty("loop").GetBoolean(), clip.Loop);
            Assert.Equal(expected.GetProperty("frameCount").GetInt32(), clip.FrameCount);
            Assert.Equal(expected.GetProperty("rawHex").GetString(),
                Convert.ToHexStringLower(catalog.ReadClipSource(clip.Address)));
            foreach (var frame in expected.GetProperty("frames").EnumerateArray())
            {
                var actual = clip.Frames[frame.GetProperty("index").GetInt32()];
                Assert.Equal(frame.GetProperty("rawWord").GetUInt16(), actual.RawWord);
                Assert.Equal(frame.GetProperty("sourceFrame").GetInt32(), actual.SourceFrameIndex);
                Assert.Equal(frame.GetProperty("orientation").GetByte(), actual.Orientation);
                Assert.Equal(frame.GetProperty("unusedBit12").GetBoolean(), actual.UninterpretedBit12);
            }
        }

        foreach (var expected in root.GetProperty("selectorTables").EnumerateArray())
        {
            var table = catalog.GetSelectorTable(expected.GetProperty("address").GetUInt16());
            AssertSource(expected, table.Source, catalog);
            Assert.Equal(expected.GetProperty("pointers").EnumerateArray().Select(value => value.GetUInt16()),
                table.Pointers.Select(pointer => pointer.Address));
            Assert.Equal(expected.GetProperty("count").GetInt32() == 4
                ? GbcThps3SpriteClipCatalog.SelectorKind.Orientation
                : GbcThps3SpriteClipCatalog.SelectorKind.SpeedBucket, table.Kind);
            foreach (var owner in expected.GetProperty("owners").EnumerateArray())
            {
                int bank, address;
                if (owner.TryGetProperty("instructionAddress", out var instruction))
                {
                    bank = 2;
                    address = instruction.GetInt32();
                }
                else if (owner.TryGetProperty("rootAddress", out var slopeRoot))
                {
                    bank = 5;
                    address = slopeRoot.GetInt32() + owner.GetProperty("slope").GetInt32() * 2;
                }
                else if (owner.TryGetProperty("descriptorAddress", out var descriptor))
                {
                    bank = 2;
                    address = descriptor.GetInt32() + owner.GetProperty("field").GetInt32();
                }
                else
                {
                    bank = 2;
                    address = owner.GetProperty("bank2Table").GetInt32() +
                              owner.GetProperty("orientation").GetInt32() * 2;
                }

                Assert.Contains(table.Owners, actual => actual.Source.Bank == bank && actual.Source.Address == address);
            }
        }

        foreach (var expected in root.GetProperty("roots").EnumerateArray())
        {
            var actual = catalog.GetRoot(expected.GetProperty("address").GetUInt16());
            AssertSource(expected, actual.Source, catalog);
            Assert.Equal(expected.GetProperty("pointers").EnumerateArray().Select(value => value.GetUInt16()),
                actual.Pointers.Select(pointer => pointer.Address));
            Assert.Equal(
                expected.GetProperty("allowedSlopeSelectors").EnumerateArray().Select(value => value.GetInt32()),
                actual.ControllerSlopeSelectors);
            var owner = expected.GetProperty("owner");
            Assert.Contains(actual.Owners,
                value => value.Source.Address == owner.GetProperty("instructionAddress").GetUInt16());
        }

        foreach (var expected in root.GetProperty("phaseDescriptors").EnumerateArray())
        {
            var actual = Assert.Single(catalog.PhaseDescriptors,
                value => value.Source.Address == expected.GetProperty("address").GetUInt16());
            AssertSource(expected, actual.Source, catalog);
            Assert.Equal(expected.GetProperty("trickSelector").GetByte(), actual.TrickSelector);
            Assert.Equal(expected.GetProperty("rate").GetUInt16(), actual.Rate);
            Assert.Equal(
                expected.GetProperty("fields").EnumerateArray()
                    .Select(value => value.GetProperty("tableAddress").GetUInt16()),
                actual.Fields.Select(value => value.Address));
        }

        Assert.Equal([16, 17], catalog.CallbackTables.Select(table => table.Records.Count));
        foreach (var source in catalog.Sources)
        {
            Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
        }
    }

    [Fact]
    public void All7653OriginalInstructionCasesMatchCompleteStateAndBoundaryResults()
    {
        var catalog = LoadCatalog();
        using var golden = LoadGolden("GbcThps3SpriteTimeline.json");
        var count = 0;
        foreach (var expected in golden.RootElement.GetProperty("sourceCases").EnumerateArray())
        {
            var before = Convert.FromHexString(expected.GetProperty("beforeHex").GetString()!);
            var root = expected.TryGetProperty("beforeRoot", out var value) ? value.GetUInt16() : (ushort)0;
            var timeline = GbcThps3SpriteTimeline.Restore(catalog, before, root);
            switch (expected.GetProperty("operation").GetString())
            {
                case "initialize": timeline.InitializeClip(U16(expected, "clipAddress"), U16(expected, "rate"), token: TestContext.Current.CancellationToken); break;
                case "orientation":
                    timeline.SelectOrientation(U16(expected, "tableAddress"), U8(expected, "selectorByte"), U16(expected, "rate"), token: TestContext.Current.CancellationToken); break;
                case "speed":
                    timeline.SelectSpeedFrame(U16(expected, "tableAddress"), expected.GetProperty("index").GetInt32(), token: TestContext.Current.CancellationToken); break;
                case "slope":
                    timeline.SelectSlope(U16(expected, "rootAddress"), U8(expected, "slopeByte"), U8(expected, "selectorByte"), U16(expected, "rate"), token: TestContext.Current.CancellationToken); break;
                case "step":
                    var step = Assert.Single(timeline.AdvanceFrame(token: TestContext.Current.CancellationToken).Steps);
                    Assert.Equal(expected.GetProperty("carry").GetBoolean(), step.Carry);
                    Assert.Equal(before[22], step.PreviousFrameIndex);
                    Assert.Equal(Word(before, 21), step.PreviousAccumulator);
                    Assert.Equal(step.SourceFrameIndex, Word(step.State.NativeBytes.ToArray(), 10));
                    Assert.Equal((byte)(step.State.NativeBytes[0] & 0x60), step.Orientation);
                    break;
                default: throw new InvalidDataException("Unknown independent source case");
            }

            var after = timeline.CaptureState();
            Assert.Equal(Convert.FromHexString(expected.GetProperty("afterHex").GetString()!), after.NativeBytes);
            Assert.Equal(1UL, after.CommandOrdinal);
            Assert.Equal(before[12], after.NativeBytes[12]);
            Assert.Equal(expected.TryGetProperty("afterRoot", out value) ? value.GetUInt16() : root,
                after.SlopeRootShadow);
            count++;
        }

        Assert.Equal(7653, count);
    }

    [Fact]
    public void All449RetainedNativeCallsMatchIncludingExplicitObjectOnlyInterruptPairs()
    {
        var catalog = LoadCatalog();
        using var golden = LoadGolden("GbcThps3SpriteTimeline.json");
        var count = 0;
        var interrupts = 0;
        foreach (var expected in golden.RootElement.GetProperty("native").GetProperty("cases").EnumerateArray())
        {
            var timeline = GbcThps3SpriteTimeline.Restore(catalog,
                Convert.FromHexString(expected.GetProperty("beforeHex").GetString()!));
            var step = Assert.Single(timeline.AdvanceFrame(token: TestContext.Current.CancellationToken).Steps);
            Assert.Equal(Convert.FromHexString(expected.GetProperty("afterHex").GetString()!), step.State.NativeBytes);
            Assert.Equal(expected.GetProperty("carry").GetBoolean(), step.Carry);
            if (!expected.GetProperty("fullBusReplayMatches").GetBoolean())
            {
                interrupts++;
            }

            count++;
        }

        Assert.Equal(449, count);
        Assert.Equal(9, interrupts);
    }

    [Fact]
    public void OldFramePrecedesCounterAndLoopClampAndUnsignedWrapStayDistinct()
    {
        var catalog = LoadCatalog();
        var looping = catalog.Clips.First(clip => clip is { Loop: true, FrameCount: > 1 });
        var clamping = catalog.Clips.First(clip => clip is { Loop: false, FrameCount: > 1 });
        foreach (var clip in new[] { looping, clamping })
        {
            var bytes = Seed(clip.Address, 0x101, (ushort)((clip.FrameCount - 1) * 256 + 255));
            var step = Assert.Single(GbcThps3SpriteTimeline.Restore(catalog, bytes).AdvanceFrame(token: TestContext.Current.CancellationToken).Steps);
            Assert.Equal(clip.Frames[^1].SourceFrameIndex, step.SourceFrameIndex);
            Assert.True(step.Carry);
            Assert.Equal(clip.Loop, step.Looped);
            Assert.Equal(!clip.Loop, step.Clamped);
            Assert.Equal(clip.Loop ? (ushort)(256 % (clip.FrameCount * 256)) : (ushort)((clip.FrameCount - 1) * 256),
                step.Accumulator);
        }

        var wrap = Seed(looping.Address, ushort.MaxValue, 1);
        var wrapped = Assert.Single(GbcThps3SpriteTimeline.Restore(catalog, wrap).AdvanceFrame(token: TestContext.Current.CancellationToken).Steps);
        Assert.True(wrapped.CounterWrapped);
        Assert.False(wrapped.Carry);
        Assert.Equal((ushort)0, wrapped.Accumulator);
        Assert.Equal(looping.Frames[0].SourceFrameIndex, wrapped.SourceFrameIndex);
    }

    [Fact]
    public void SelectionRetainsOriginalGroupAndExternalRootShadowAndCanRepairStaleState()
    {
        var catalog = LoadCatalog();
        var row = catalog.GetSelectorTable(0x401C);
        var seed = Seed(row.Pointers[0].Address, 0x123, 0xFFFF);
        seed[12] = 0xFE;
        var timeline = GbcThps3SpriteTimeline.Restore(catalog, seed, 0xCAFE);
        var selected = timeline.SelectOrientation(row.Address, 0xFF, 0x321, token: TestContext.Current.CancellationToken);
        Assert.Equal(GbcThps3SpriteTimeline.AccumulatorDisposition.Retained, selected.Accumulator);
        Assert.Equal((ushort)0xFFFF, Word(selected.State.NativeBytes.ToArray(), 21));
        Assert.Equal((ushort)0xCAFE, selected.State.SlopeRootShadow);
        Assert.Equal((byte)0xFE, selected.State.NativeBytes[12]);
        var checkpoint = timeline.CaptureState();
        Assert.Throws<InvalidDataException>(() => timeline.AdvanceFrame(token: TestContext.Current.CancellationToken));
        AssertSnapshot(checkpoint, timeline.CaptureState());
        var initialized = timeline.InitializeClip(row.Pointers[1].Address, 0, token: TestContext.Current.CancellationToken);
        Assert.Equal(GbcThps3SpriteTimeline.AccumulatorDisposition.Reset, initialized.Accumulator);
        Assert.Equal((ushort)0, Word(initialized.State.NativeBytes.ToArray(), 21));
        Assert.Equal((byte)0xFE, initialized.State.NativeBytes[12]);
        timeline.AdvanceFrame(token: TestContext.Current.CancellationToken);
        // The controller's4628 gate is not added to original384B itself.
        Assert.Equal((ushort)0x4638, catalog.GetRoot(0x4628).Pointers[7].Address);
        timeline.SelectSlope(0x4628, 255, 255, 0, token: TestContext.Current.CancellationToken);
    }

    [Fact]
    public void BatchBoundsCancellationAndOrdinalOverflowRollBackEveryByteAndRoot()
    {
        var catalog = LoadCatalog();
        var timeline = GbcThps3SpriteTimeline.Restore(catalog, Seed(0x4010, 0, 0), 0xABCD);
        var checkpoint = timeline.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            timeline.AdvanceFrames(2, new GbcThps3SpriteTimeline.ExecutionBounds(1), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            timeline.AdvanceFrames(3, new GbcThps3SpriteTimeline.ExecutionBounds(MaxSourceReads: 7), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            timeline.SelectSlope(0x4000, 0, 0, 1, new GbcThps3SpriteTimeline.ExecutionBounds(MaxSourceReads: 2), TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => timeline.AdvanceFrame(token: new CancellationToken(true)));
        AssertSnapshot(checkpoint, timeline.CaptureState());
        timeline = GbcThps3SpriteTimeline.Restore(catalog, Seed(0x4010, 0, 0), 0xABCD, ulong.MaxValue - 1);
        checkpoint = timeline.CaptureState();
        Assert.Throws<OverflowException>(() => timeline.AdvanceFrames(2, token: TestContext.Current.CancellationToken));
        AssertSnapshot(checkpoint, timeline.CaptureState());
        var batch = GbcThps3SpriteTimeline.Restore(catalog, Seed(0x4010, 0, 0));
        var result = batch.AdvanceFrames(3, token: TestContext.Current.CancellationToken);
        Assert.Equal(new ulong[] { 1, 2, 3 }, result.Steps.Select(step => step.State.CommandOrdinal));
        Assert.Equal(9, result.SourceReads);
    }

    [Fact]
    public void SnapshotCatalogAndResultCollectionsAreIsolatedAndInputsRemainSourceBound()
    {
        var rom = LoadRom();
        var catalog = GbcThps3SpriteClipCatalog.Load(rom, TestContext.Current.CancellationToken);
        var source = catalog.ReadClipSource(0x4010);
        Array.Fill(rom, (byte)0);
        var seed = Seed(0x4010, 0, 0);
        var timeline = GbcThps3SpriteTimeline.Restore(catalog, seed);
        Array.Fill(seed, (byte)255);
        var snapshot = timeline.CaptureState();
        var result = timeline.AdvanceFrame(token: TestContext.Current.CancellationToken);
        Assert.Equal(source, catalog.ReadClipSource(0x4010));
        Array.Fill(source, (byte)0);
        Assert.NotEqual(Hash(source), Hash(catalog.ReadClipSource(0x4010)));
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)snapshot.NativeBytes)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps3SpriteTimeline.FrameStep>)result.Steps).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps3SpriteClipCatalog.Clip>)catalog.Clips).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps3SpriteClipCatalog.FrameWord>)catalog.Clips[0].Frames).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.InitializeClip(0x4011, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.SelectOrientation(0x7000, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => timeline.SelectOrientation(0x431C, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => timeline.SelectSpeedFrame(0x401C, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.SelectSpeedFrame(0x431C, 5, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.AdvanceFrames(0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.AdvanceFrames(4097, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            timeline.AdvanceFrame(new GbcThps3SpriteTimeline.ExecutionBounds(MaxSourceReads: 0), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => GbcThps3SpriteTimeline.Restore(catalog, new byte[26]));
        Assert.Throws<InvalidDataException>(() =>
            GbcThps3SpriteTimeline.Restore(catalog, snapshot with { RomSha256 = "other" }));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(catalog.Clips[0].Source with { Bytes = 1 }));
        Assert.Throws<InvalidDataException>(() => GbcThps3SpriteClipCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps3SpriteClipCatalog.Load(rom, new CancellationToken(true)));
    }

    private static void AssertSnapshot(GbcThps3SpriteTimeline.Snapshot expected, GbcThps3SpriteTimeline.Snapshot actual)
    {
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
        Assert.Equal(expected.SlopeRootShadow, actual.SlopeRootShadow);
        Assert.Equal(expected.CommandOrdinal, actual.CommandOrdinal);
    }

    private static void AssertSource(JsonElement expected, GbcThps3SpriteClipCatalog.Source actual,
        GbcThps3SpriteClipCatalog catalog)
    {
        Assert.Equal(expected.GetProperty("bank").GetByte(), actual.Bank);
        Assert.Equal(expected.GetProperty("address").GetUInt16(), actual.Address);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Sha256, Hash(catalog.ReadSource(actual)));
    }

    private static byte[] Seed(ushort address, ushort rate, ushort accumulator)
    {
        var bytes = Enumerable.Range(0, 27).Select(index => (byte)(index * 7)).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(17), address);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(19), rate);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(21), accumulator);
        return bytes;
    }

    private GbcThps3SpriteClipCatalog LoadCatalog()
    {
        return GbcThps3SpriteClipCatalog.Load(LoadRom());
    }

    private byte[] LoadRom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 cartridge unavailable");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden(string name)
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "GBC goldens unavailable");
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, name)));
    }

    private static ushort U16(JsonElement value, string property)
    {
        return value.GetProperty(property).GetUInt16();
    }

    private static byte U8(JsonElement value, string property)
    {
        return value.GetProperty(property).GetByte();
    }

    private static ushort Word(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}