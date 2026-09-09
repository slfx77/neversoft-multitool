using System.Buffers.Binary;
using System.Collections;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacPedestrianBankTests(TestPaths paths)
{
    [CorpusFact]
    public void AllSourceTablesFramesClipsAndAuthoredPlacementsMatchIndependentOriginalBytes()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Load();
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(root.GetProperty("armSha256").GetString(), source.ArmSha256);
        Assert.Equal(root.GetProperty("bankSha256").GetString(), source.BankSha256);
        Assert.Equal(347456, source.BankSize);
        Assert.Equal(31, source.Configs.Count);
        Assert.Equal(583, source.Frames.Count);
        Assert.Equal(934, source.FrameTables.Sum(table => table.FrameOffsets.Count));
        foreach (var row in root.GetProperty("tables").EnumerateArray())
        {
            var table = source.FrameTables[Int(row, "index")];
            Assert.Equal(Int(row, "loaderOffset"), table.Loader.Offset);
            Assert.Equal(row.GetProperty("loaderSha256").GetString(), table.Loader.Sha256);
            Assert.Equal(Int(row, "literalOffset"), table.LoaderLiteralOffset);
            Assert.Equal(Int(row, "tableOffset"), table.Source.Offset);
            Assert.Equal(Hex(row, "tableBytes"), table.Source.Data);
            Assert.Equal(Ints(row, "frameOffsets"), table.FrameOffsets);
            Assert.Equal(table.FrameOffsets, table.PhysicalFrames.Select(index => source.Frames[index].Source.Offset));
        }

        foreach (var row in root.GetProperty("frames").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var frame = source.Frames[Int(row, "index")];
            Assert.Equal(Int(row, "offset"), frame.Source.Offset);
            Assert.Equal(Int(row, "length"), frame.Source.Size);
            Assert.Equal(row.GetProperty("sha256").GetString(), frame.Source.Sha256);
            Assert.Equal(Hex(row, "headerHex"), frame.Source.Data.AsSpan(0, 8).ToArray());
            Assert.Equal(Ints(row, "dimensionBytes"), new[] { (int)frame.WidthTiles, frame.HeightTiles });
            Assert.Equal(Int(row, "tileCount"), frame.TileCount);
            Assert.Equal(Int(row, "componentCount"), frame.ComponentCount);
            Assert.Equal(row.GetProperty("opaqueHeaderWord").GetUInt32(), frame.OpaqueHeaderWord);
            foreach (var componentRow in row.GetProperty("components").EnumerateArray())
            {
                var component = frame.Components[Int(componentRow, "index")];
                Assert.Equal(Int(componentRow, "offset"), component.Source.Offset);
                Assert.Equal(Hex(componentRow, "rawHex"), component.Source.Data);
                Assert.Equal(Int(componentRow, "tileWidth"), component.TileWidth);
                Assert.Equal(Int(componentRow, "tileHeight"), component.TileHeight);
                Assert.Equal(Int(componentRow, "tiles"), component.TileCount);
                Assert.Equal(Int(componentRow, "storedOrder"), component.StoredOrder);
                Assert.Equal(Int(componentRow, "packedAttribute0"), component.Attribute0);
                Assert.Equal(Int(componentRow, "packedAttribute1"), component.Attribute1);
                Assert.Equal(Int(componentRow, "tileOffset"), component.TileOffset);
            }
        }

        foreach (var row in root.GetProperty("configs").EnumerateArray())
        {
            var config = source.Configs[Int(row, "index")];
            Assert.Equal(Int(row, "offset"), config.Source.Offset);
            Assert.Equal(Hex(row, "rawHex"), config.Source.Data);
            Assert.Equal(Int(row, "literalOffset"), config.LoaderLiteralOffset);
            Assert.Equal(Int(row, "frameTableIndex"), config.FrameTableIndex);
            Assert.Equal(Int(row, "paletteIndex"), config.PaletteIndex);
            var words = Ints(row, "rawWords");
            Assert.Equal(words[0], config.FrameTableOffset);
            Assert.Equal(words[1], config.ClipTableOffset);
            Assert.Equal(row.GetProperty("clips").GetArrayLength(), config.Clips.Count);
            foreach (var clipRow in row.GetProperty("clips").EnumerateArray())
            {
                var clip = config.Clips[Int(clipRow, "index")];
                Assert.Equal(Int(clipRow, "offset"), clip.Source.Offset);
                Assert.Equal(Hex(clipRow, "rawHex"), clip.Source.Data);
                Assert.Equal(Int(clipRow, "step"), clip.Step);
                Assert.Equal(Int(clipRow, "first"), clip.FirstFrameReference);
                Assert.Equal(Int(clipRow, "count"), clip.TickCount);
                Assert.Equal(Int(clipRow, "restart"), clip.RestartTick);
                Assert.Equal(clipRow.GetProperty("drawFlags").GetUInt32(), clip.DrawFlags);
            }
        }

        Assert.Equal(Hex(root, "paletteRawHex"), source.PaletteSource.Data);
        Assert.Equal(Ints(root, "paletteRgb565"), source.Palette.Select(color => (int)color.Rgb565));
        foreach (var row in root.GetProperty("levels").EnumerateArray())
        {
            var level = source.Placements[Int(row, "index")];
            Assert.Equal(row.GetProperty("name").GetString(), level.Name);
            Assert.Equal(Int(row, "parentOffset"), level.ParentOffset);
            Assert.Equal(Int(row, "headerOffset"), level.HeaderOffset);
            Assert.Equal(Int(row, "tableOffset"), level.Source.Offset);
            Assert.Equal(Hex(row, "rawHex"), level.Source.Data);
            Assert.Equal(Int(row, "terminalOffset"), level.Terminator.Offset);
            Assert.Equal(Hex(row, "terminalHex"), level.Terminator.Data);
            Assert.Equal(row.GetProperty("records").GetArrayLength(), level.Records.Count);
            foreach (var placementRow in row.GetProperty("records").EnumerateArray())
            {
                var placement = level.Records[Int(placementRow, "index")];
                Assert.Equal(Int(placementRow, "offset"), placement.Source.Offset);
                Assert.Equal(Hex(placementRow, "rawHex"), placement.Source.Data);
                Assert.Equal(Int(placementRow, "configIndex"), placement.ConfigIndex);
                Assert.Equal(Int(placementRow, "selectorByte1"), placement.SelectorByte1);
                Assert.Equal(Int(placementRow, "selectorHalfword8"), placement.SelectorHalfword8);
                Assert.Equal(Ints(placementRow, "storedXYZ"),
                    new[] { (int)placement.StoredX, placement.StoredY, placement.StoredZ });
                Assert.Equal(Ints(placementRow, "rawXYZ"), new[] { placement.RawX, placement.RawY, placement.RawZ });
                Assert.Equal(placementRow.GetProperty("word28").GetUInt32(), placement.Word28);
            }
        }

        Assert.Equal(107, source.Placements.Sum(level => level.Records.Count));
    }

    [CorpusFact]
    public void AllPhysicalFramesAndFourExplicitFlipVariantsMatchIndependentPixelsAndTileDecisions()
    {
        var source = Load();
        using var golden = Golden();
        var root = golden.RootElement;
        var views = 0;
        var pixels = 0;
        var draws = 0;
        foreach (var row in root.GetProperty("views").EnumerateArray())
        {
            var tableIndex = Int(row, "table");
            var config = source.Configs.Single(config => config.FrameTableIndex == tableIndex);
            var offset = Int(row, "frameOffset");
            var table = source.FrameTables[tableIndex];
            var reference = Enumerable.Range(0, table.FrameOffsets.Count)
                .First(index => table.FrameOffsets[index] == offset);
            var flags = (row.GetProperty("flipX").GetBoolean() ? 0x10000000U : 0) |
                        (row.GetProperty("flipY").GetBoolean() ? 0x20000000U : 0);
            var rendered = source.Render(config.Index, reference, flags, TestContext.Current.CancellationToken);
            Assert.Equal(Int(row, "frame"), rendered.PhysicalFrameIndex);
            Assert.Equal(Ints(row, "bounds"),
                new[] { rendered.Bounds.Left, rendered.Bounds.Top, rendered.Bounds.Width, rendered.Bounds.Height });
            Assert.Equal(row.GetProperty("rgbaSha256").GetString(), Hash(rendered.Rgba));
            Assert.Equal(Int(row, "draws"), rendered.Draws.Count);
            using var stream = new MemoryStream();
            foreach (var draw in rendered.Draws)
            {
                Words(stream, draw.Component, draw.Row, draw.Column, draw.SourceOffset, draw.X, draw.Y,
                    draw.FlipX ? 1 : 0, draw.FlipY ? 1 : 0);
            }

            Assert.Equal(row.GetProperty("drawSha256").GetString(), Hash(stream.ToArray()));
            views++;
            pixels += rendered.Bounds.Width * rendered.Bounds.Height;
            draws += rendered.Draws.Count;
        }

        Assert.Equal(2332, views);
        Assert.Equal(Int(root, "pixels"), pixels);
        Assert.Equal(Int(root, "tileDecisions"), draws);
    }

    [CorpusFact]
    public void EveryAuthoredClockUpdateMatchesIndependentLiteralAndClosedFormReference()
    {
        var source = Load();
        using var golden = Golden();
        var total = 0;
        foreach (var row in golden.RootElement.GetProperty("configs").EnumerateArray())
        {
            foreach (var clip in row.GetProperty("clips").EnumerateArray())
            {
                var count = Int(clip, "samples");
                var updates = Enumerable.Range(0, count).ToArray();
                var timeline = source.SampleClip(Int(row, "index"), Int(clip, "index"), updates,
                    token: TestContext.Current.CancellationToken);
                Assert.False(timeline.StepOverridden);
                Assert.Equal(Int(clip, "step"), timeline.Step);
                Assert.Equal(ZodiacPedestrianBank.NativeTimingPolicy, timeline.TimingPolicy);
                using var stream = new MemoryStream();
                foreach (var sample in timeline.Samples)
                {
                    Assert.Equal("selected", sample.Status);
                    Assert.True(sample.WithinClip);
                    Assert.Equal(clip.GetProperty("drawFlags").GetUInt32(), sample.DrawFlags);
                    Words(stream, sample.Update, sample.State.Cursor, sample.State.Step, sample.State.CrossedEnd ? 1 : 0,
                        sample.Tick, sample.FrameReferenceIndex, sample.PhysicalFrameIndex!.Value,
                        sample.FrameOffset!.Value);
                }

                Assert.Equal(clip.GetProperty("stateSha256").GetString(), Hash(stream.ToArray()));
                total += timeline.Samples.Count;
            }
        }

        Assert.Equal(46158, total);
    }

    [CorpusFact]
    public void CarrierSnapshotsReturnedBytesAndRasterBuffersCannotModifyLaterResults()
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var bank = ZodiacCorpus.ReadMember(paths, "peddata.lvc");
        var source = ZodiacPedestrianBank.Load(prc, bank);
        var before = source.Render(0, 0);
        var pixelHash = Hash(before.Rgba);
        var configBytes = source.Configs[0].Source.Data;
        prc.AsSpan().Clear();
        bank.AsSpan().Clear();
        before.Rgba.AsSpan().Clear();
        configBytes.AsSpan().Clear();
        var exported = source.ReadBankBytes();
        exported.AsSpan().Clear();
        Assert.Equal(pixelHash, Hash(source.Render(0, 0).Rgba));
        Assert.Equal(ZodiacPedestrianBank.SupportedBankSha256, Hash(source.ReadBankBytes()));
        Assert.NotEqual(configBytes, source.Configs[0].Source.Data);
        var configList = Assert.IsAssignableFrom<IList<ZodiacPedestrianBank.Config>>(source.Configs);
        Assert.True(configList.IsReadOnly);
        Assert.Throws<NotSupportedException>(configList.Clear);
        var componentList = Assert.IsAssignableFrom<IList<ZodiacPedestrianBank.SpriteComponent>>(source.Frames[0].Components);
        Assert.True(componentList.IsReadOnly);
        Assert.Throws<NotSupportedException>(componentList.Clear);
    }

    [CorpusFact]
    public void InvalidSourceAndExplicitRequestsRejectWhileUnavailableNativeReferencesRemainTyped()
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var bank = ZodiacCorpus.ReadMember(paths, "peddata.lvc");
        var changed = bank.ToArray();
        changed[^1] ^= 1;
        Assert.Throws<NotSupportedException>(() => ZodiacPedestrianBank.Load(prc, changed));
        Assert.Throws<InvalidDataException>(() => ZodiacPedestrianBank.Load(prc, bank[..^1]));
        Assert.Throws<InvalidDataException>(() => ZodiacPedestrianBank.Load([], bank));
        var source = ZodiacPedestrianBank.Load(prc, bank);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Render(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Render(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Render(0, 10000));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Render(0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.SampleClip(0, 100, [0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.SampleClip(0, 0, [0], 32768));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.SampleClip(0, 0, new int[4097]));
        Assert.Throws<ArgumentException>(() => source.SampleClip(0, 0, [1, 0]));
        Assert.Throws<ArgumentException>(() => source.SampleClip(0, 0, [65537]));
        var reverse = source.SampleClip(0, 0, [0, 1, 1], -1);
        Assert.True(reverse.StepOverridden);
        Assert.Equal("selected", reverse.Samples[0].Status);
        Assert.Equal(reverse.Samples[1], reverse.Samples[2]);
        Assert.Equal("unavailable-native-frame", reverse.Samples[1].Status);
        Assert.Null(reverse.Samples[1].PhysicalFrameIndex);
        Assert.False(reverse.Samples[1].WithinClip);
        Assert.Equal(-1, reverse.Samples[1].Tick);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => source.Render(0, 0, token: cancel.Token));
        Assert.Throws<OperationCanceledException>(() => source.SampleClip(0, 0, [0], token: cancel.Token));
    }

    [Fact]
    public void SingleBoundaryAdjustmentSignedWrapFractionDiscardAndHoldAreLiteral()
    {
        Assert.Equal(new ZodiacPedestrianBank.ClockState(297, 42, false),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(255, 42, true), 2, 1));
        Assert.Equal(new ZodiacPedestrianBank.ClockState(256, 42, true),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(511, 42, false), 2, 1));
        // A large step applies the source's boundary adjustment exactly once.
        Assert.Equal(new ZodiacPedestrianBank.ClockState(512, 768, true),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(0, 768, false), 2, 1));
        Assert.Equal(new ZodiacPedestrianBank.ClockState(-1, -1, false),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(0, -1, true), 7, 0));
        Assert.Equal(new ZodiacPedestrianBank.ClockState(int.MinValue, 1, false),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(int.MaxValue, 1, true), 7, 0));
        Assert.Equal(new ZodiacPedestrianBank.ClockState(11, 0, true),
            ZodiacPedestrianBank.Advance(new ZodiacPedestrianBank.ClockState(11, 0, true), 0, 0));
        Assert.Throws<ArgumentNullException>(() => ZodiacPedestrianBank.Load(null!, [], TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => ZodiacPedestrianBank.Load([], null!, TestContext.Current.CancellationToken));
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.Throws<OperationCanceledException>(() => ZodiacPedestrianBank.Load([], [], token.Token));
    }

    private ZodiacPedestrianBank Load()
    {
        return ZodiacPedestrianBank.Load(ZodiacCorpus.ReadPrc(paths),
            ZodiacCorpus.ReadMember(paths, "peddata.lvc"), TestContext.Current.CancellationToken);
    }

    [CorpusFact]
    public void SampleEnumerationIsBoundedEvenWhenTheCollectionReportsAnIncorrectCount()
    {
        var source = Load();
        var updates = new OverEnumeratingUpdates();
        Assert.Throws<ArgumentException>(() => source.SampleClip(0, 0, updates));
        Assert.Equal(ZodiacPedestrianBank.MaximumSamples + 1, updates.Enumerated);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacPedestrians.json")));
    }

    private static int Int(JsonElement element, string property)
    {
        return element.GetProperty(property).GetInt32();
    }

    private static int[] Ints(JsonElement element, string property)
    {
        return element.GetProperty(property).EnumerateArray().Select(value => unchecked((int)value.GetInt64()))
            .ToArray();
    }

    private static byte[] Hex(JsonElement element, string property)
    {
        return Convert.FromHexString(element.GetProperty(property).GetString()!);
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    private static void Words(Stream stream, params int[] values)
    {
        Span<byte> bytes = stackalloc byte[4];
        foreach (var value in values)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }
    }

    private sealed class OverEnumeratingUpdates : IReadOnlyList<int>
    {
        public int Enumerated { get; private set; }
        public int Count => 1;
        public int this[int index] => 0;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S2190",
            Justification = "This hostile enumerator is intentionally unbounded to verify the operation's enumeration budget despite Count reporting one.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "IteratorNeverReturns",
            Justification = "The hostile infinite enumerator verifies that the operation enforces its enumeration budget despite Count reporting one.")]
        public IEnumerator<int> GetEnumerator()
        {
            while (true)
            {
                Enumerated++;
                yield return 0;
            }
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}