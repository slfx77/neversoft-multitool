using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3AudioTests(TestPaths paths)
{
    [Fact]
    public void CatalogMatchesIndependentSelectorAndBothDriverTables()
    {
        var (catalog, rom) = Catalog();
        using var golden = Golden();
        var expected = golden.RootElement;
        Assert.Equal(43, catalog.GameSelectors.Count);
        Assert.Equal([32, 7], catalog.Drivers.Select(driver => driver.Sequences.Count));
        Assert.Equal([1, 32], catalog.Drivers.Select(driver => driver.SecondaryEffects.Count));
        foreach (var selector in catalog.GameSelectors)
        {
            var row = expected.GetProperty("gameSelectors")[selector.Index];
            CheckSource(selector.Source, row.GetProperty("source"), rom);
            Assert.Equal(row.GetProperty("flags").GetInt32(), selector.Flags);
            Assert.Equal(row.GetProperty("selection").GetInt32(), selector.Selection);
            Assert.Equal(row.GetProperty("driverBank").GetInt32(), selector.DriverBank);
            Assert.Equal(row.GetProperty("enableAddress").GetInt32(), selector.EnableAddress);
            Assert.Equal(row.GetProperty("queueB").GetInt32(), selector.QueueB);
            Assert.Equal(row.GetProperty("driverEntry").GetInt32(), selector.DriverEntry);
            Assert.True(selector.ComparesRetainedSelection);
            Assert.Equal(row.GetProperty("updatesRetainedSelection").GetBoolean(), selector.UpdatesRetainedSelection);
        }

        foreach (var driver in catalog.Drivers)
        {
            var native = expected.GetProperty("drivers").EnumerateArray()
                .Single(row => row.GetProperty("bank").GetInt32() == driver.Bank);
            foreach (var sequence in driver.Sequences)
            {
                var row = native.GetProperty("sequences")[sequence.Index];
                CheckSource(sequence.Source, row.GetProperty("source"), rom);
                Assert.Equal(row.GetProperty("rawHex").GetString(),
                    Convert.ToHexStringLower(catalog.ReadSequenceDescriptor(driver.Bank, sequence.Index)));
                Assert.Equal(row.GetProperty("rateDivider").GetInt32(), sequence.RateDivider);
                Assert.Equal(row.GetProperty("channelMask").GetInt32(), sequence.ChannelMask);
                Assert.Equal(row.GetProperty("bytesRead").GetInt32(), sequence.BytesRead);
                Assert.Contains("source order-list starts", sequence.ExtentPolicy);
                Assert.Contains("not inferred", sequence.ExtentPolicy);
                Assert.Equal(row.GetProperty("unreadTailHex").GetString(),
                    Convert.ToHexStringLower(rom.AsSpan(sequence.UnreadTail.RomOffset, sequence.UnreadTail.Bytes)));
                foreach (var channel in sequence.Channels)
                {
                    var source = row.GetProperty("channels")[channel.Index];
                    Assert.Equal(source.GetProperty("operation").GetString() == "replaceOrderList",
                        channel.ReplacesOrderList);
                    if (channel.ReplacesOrderList)
                    {
                        Assert.Equal(source.GetProperty("address").GetInt32(), channel.OrderAddress);
                        CheckSource(channel.PointerSource!, source.GetProperty("pointerSource"), rom);
                    }
                    else
                    {
                        Assert.Null(channel.OrderAddress);
                    }
                }

                if (sequence.WaveInitialization is { } wave)
                {
                    var value = row.GetProperty("waveInitialization");
                    Assert.Equal(0x3F, driver.Bank);
                    Assert.Equal(value.GetProperty("envelopeAddress").GetInt32(), wave.EnvelopeAddress);
                    CheckSource(wave.Wave, value.GetProperty("wave"), rom);
                }
                else
                {
                    Assert.Equal(JsonValueKind.Null, row.GetProperty("waveInitialization").ValueKind);
                }
            }

            foreach (var effect in driver.SecondaryEffects)
            {
                var row = native.GetProperty("secondaryEffects").EnumerateArray()
                    .Single(row => row.GetProperty("index").GetInt32() == effect.Index);
                CheckSource(effect.Source, row.GetProperty("source"), rom);
                Assert.Equal(row.GetProperty("priority").GetInt32(), effect.Priority);
                Assert.Equal(row.GetProperty("patternAddress").GetInt32(), effect.PatternAddress);
                Assert.Contains("pattern/event-stream", effect.ExtentPolicy);
                Assert.Equal(row.GetProperty("nativeChannelValue").GetInt32(), effect.NativeChannelValue);
                Assert.Equal(row.GetProperty("channel").GetString(), effect.Channel);
            }

            Assert.Equal(Hash(catalog.ReadPrimaryTable(driver.Bank)), driver.PrimaryTable.Sha256);
            Assert.Equal(Hash(catalog.ReadSecondaryTable(driver.Bank)), driver.SecondaryTable.Sha256);
        }

        Assert.Equal(6, catalog.Drivers[0].UnresolvedSecondaryTail!.Bytes);
        Assert.Null(catalog.Drivers[1].UnresolvedSecondaryTail);
    }

    [Fact]
    public void CountDrivenPackedAndNibbleResourcesMatchIndependentHashesAndOverlaps()
    {
        var (catalog, rom) = Catalog();
        using var golden = Golden();
        Assert.Equal(8, catalog.Streams.Count);
        Assert.Equal(1462, catalog.Streams.Sum(stream => stream.Blocks));
        foreach (var stream in catalog.Streams)
        {
            var expected = golden.RootElement.GetProperty("streams")[stream.Index];
            CheckSource(stream.Descriptor, expected.GetProperty("descriptor"), rom);
            CheckSource(stream.Source, expected.GetProperty("source"), rom);
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(),
                Convert.ToHexStringLower(catalog.ReadStreamDescriptor(stream.Index)));
            Assert.Equal(expected.GetProperty("priority").GetInt32(), stream.Priority);
            Assert.Equal(expected.GetProperty("blocks").GetInt32(), stream.Blocks);
            Assert.Equal(stream.Blocks * 16, catalog.ReadPackedStream(stream.Index).Length);
            Assert.Equal(stream.Source.Sha256, Hash(catalog.ReadPackedStream(stream.Index)));
            var nibbles = catalog.ReadNibbleIndices(stream.Index);
            Assert.Equal(stream.StoredNibbles, nibbles.Length);
            Assert.All(nibbles, value => Assert.InRange(value, (byte)0, (byte)15));
            Assert.Equal(expected.GetProperty("nibbleSha256").GetString(), Hash(nibbles));
            var overlaps = expected.GetProperty("overlapsOtherCopiedSpans").EnumerateArray().ToArray();
            Assert.Equal(overlaps.Length, stream.Overlaps.Count);
            foreach (var overlap in stream.Overlaps)
            {
                Assert.Contains(overlaps, row => row.GetProperty("index").GetInt32() == overlap.OtherStreamIndex
                                                 && row.GetProperty("bytes").GetInt32() == overlap.Bytes);
            }
        }

        Assert.Contains(catalog.Streams.SelectMany(stream => stream.Overlaps), overlap => overlap.Bytes == 8);
        Assert.Contains(catalog.Streams.SelectMany(stream => stream.Overlaps), overlap => overlap.Bytes == 12);
    }

    [Fact]
    public void EveryBlockMatchesOriginalSourceInstructionStateAndOrderedWriteHashes()
    {
        var (catalog, _) = Catalog();
        using var golden = Golden();
        var total = 0;
        foreach (var expected in golden.RootElement.GetProperty("streams").EnumerateArray())
        {
            var index = expected.GetProperty("index").GetInt32();
            var replay = expected.GetProperty("sourceReplay");
            var stream = GbcThps3WaveStream.Restore(catalog,
                Convert.FromHexString(replay.GetProperty("beforeHex").GetString()!));
            var setup = stream.RequestStream(index, (byte)replay.GetProperty("preSetupNr51").GetInt32(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(setup.Accepted);
            Assert.Equal(replay.GetProperty("afterSetupHex").GetString(), StateHex(setup.State));
            AssertRawWrites(replay.GetProperty("setupWrites"), setup.Writes);
            foreach (var step in replay.GetProperty("steps").EnumerateArray())
            {
                var block = step.GetProperty("block").GetInt32();
                var result = stream.ServiceTimer(step.GetProperty("interruptedBank").GetInt32(), true, cancellationToken: TestContext.Current.CancellationToken);
                Assert.True(result.Copied);
                Assert.Equal(index, result.Block!.StreamIndex);
                Assert.Equal(block, result.Block.BlockIndex);
                Assert.Equal(block == catalog.Streams[index].Blocks - 1, result.FinalBlock);
                Assert.Equal(step.GetProperty("afterHex").GetString(), StateHex(result.State));
                Assert.Equal(step.GetProperty("writeCount").GetInt32(), result.Writes.Count);
                Assert.Equal(step.GetProperty("writesSha256").GetString(), WriteHash(result.Writes));
                total++;
            }

            Assert.False(stream.ServiceTimer(0x3D, true, cancellationToken: TestContext.Current.CancellationToken).Copied);
            Assert.Empty(stream.ServiceTimer(0x3D, true, cancellationToken: TestContext.Current.CancellationToken).Writes);
        }

        Assert.Equal(1462, total);
    }

    [Fact]
    public void NativeBizHawkReplayMatchesEveryStateWriteAndExactInstructionContext()
    {
        var (catalog, _) = Catalog();
        using var golden = Golden();
        var capture = golden.RootElement.GetProperty("nativeCapture");
        var stream = GbcThps3WaveStream.Restore(catalog,
            Convert.FromHexString(capture.GetProperty("beforeHex").GetString()!));
        var setup = stream.RequestStream(capture.GetProperty("stream").GetInt32(), (byte)capture.GetProperty("preSetupNr51").GetInt32(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(setup.Accepted);
        Assert.Equal(capture.GetProperty("afterSetupHex").GetString(), StateHex(setup.State));
        AssertNativeWrites(capture.GetProperty("setupWrites"), setup.Writes);
        var count = setup.Writes.Count;
        foreach (var step in capture.GetProperty("steps").EnumerateArray())
        {
            var bank = step.GetProperty("interruptedBank").GetInt32();
            var result = stream.ServiceTimer(bank, true, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(bank, result.RestoredBank);
            Assert.Equal(step.GetProperty("afterHex").GetString(), StateHex(result.State));
            AssertNativeWrites(step.GetProperty("writes"), result.Writes);
            count += result.Writes.Count;
        }

        Assert.Equal(5825, count);
        Assert.Equal(253, capture.GetProperty("steps").GetArrayLength());
    }

    [Fact]
    public void SourcePriorityGateMatchesAllSeventyTwoIndependentCases()
    {
        var (catalog, _) = Catalog();
        using var golden = Golden();
        var cases = golden.RootElement.GetProperty("priorityCases");
        Assert.Equal(72, cases.GetArrayLength());
        foreach (var row in cases.EnumerateArray())
        {
            var before = Convert.FromHexString(row.GetProperty("beforeHex").GetString()!);
            var stream = GbcThps3WaveStream.Restore(catalog, before);
            var result = stream.RequestStream(row.GetProperty("stream").GetInt32(), (byte)row.GetProperty("preSetupNr51").GetInt32(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("accepted").GetBoolean(), result.Accepted);
            Assert.Equal(row.GetProperty("afterHex").GetString(), StateHex(result.State));
            AssertRawWrites(row.GetProperty("writes"), result.Writes);
            Assert.Equal(0xA7, result.State.NativeBytes[6]);
        }
    }

    [Fact]
    public void DisabledModeAndEmptyCountsPreserveOpaqueNativeBytes()
    {
        var (catalog, _) = Catalog();
        var bytes = new byte[] { 7, 9, 1, 0xF0, 0x22, 0x33, 0xA7, 1 };
        var stream = GbcThps3WaveStream.Restore(catalog, bytes, 41);
        var result = stream.ServiceTimer(0, false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Copied);
        Assert.Empty(result.Writes);
        Assert.Equal(bytes, result.State.NativeBytes);
        Assert.Equal(41UL, result.State.WriteOrdinal);
        bytes[0] = bytes[1] = 0;
        stream = GbcThps3WaveStream.Restore(catalog, bytes);
        Assert.Equal(bytes, stream.ServiceTimer(63, true, cancellationToken: TestContext.Current.CancellationToken).State.NativeBytes);
    }

    [Fact]
    public void BoundsCancellationInvalidOwnershipAndOrdinalOverflowRollBack()
    {
        var (catalog, _) = Catalog();
        var stream = GbcThps3WaveStream.Restore(catalog, new byte[8]);
        var before = stream.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            stream.RequestStream(0, 0xFF, new GbcThps3WaveStream.ExecutionBounds(4), TestContext.Current.CancellationToken));
        EqualState(before, stream.CaptureState());
        stream.RequestStream(0, 0xFF, cancellationToken: TestContext.Current.CancellationToken);
        before = stream.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            stream.ServiceTimer(1, true, new GbcThps3WaveStream.ExecutionBounds(23), cancellationToken: TestContext.Current.CancellationToken));
        EqualState(before, stream.CaptureState());
        Assert.Throws<OperationCanceledException>(() =>
            stream.ServiceTimer(1, true, cancellationToken: new CancellationToken(true)));
        EqualState(before, stream.CaptureState());
        var invalid = GbcThps3WaveStream.Restore(catalog, [1, 0, 1, 0x3E, 0, 0x40, 0xA7, 1]);
        before = invalid.CaptureState();
        Assert.Throws<InvalidDataException>(() => invalid.ServiceTimer(1, true, cancellationToken: TestContext.Current.CancellationToken));
        EqualState(before, invalid.CaptureState());
        var exhausted = GbcThps3WaveStream.Restore(catalog, new byte[8], ulong.MaxValue);
        before = exhausted.CaptureState();
        Assert.Throws<OverflowException>(() => exhausted.RequestStream(1, 0, cancellationToken: TestContext.Current.CancellationToken));
        EqualState(before, exhausted.CaptureState());
    }

    [Fact]
    public void SnapshotsCatalogCopiesAndReturnedWritesStayIsolated()
    {
        var (catalog, rom) = Catalog();
        Array.Fill(rom, (byte)0);
        var packed = catalog.ReadPackedStream(6);
        Array.Fill(packed, (byte)0);
        Assert.Equal(catalog.Streams[6].Source.Sha256, Hash(catalog.ReadPackedStream(6)));
        var seed = new byte[8];
        var stream = GbcThps3WaveStream.Restore(catalog, seed);
        Array.Fill(seed, (byte)0xFF);
        var initial = stream.CaptureState();
        Assert.All(initial.NativeBytes, value => Assert.Equal(0, value));
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)initial.NativeBytes)[0] = 4);
        var setup = stream.RequestStream(6, 0, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps3WaveStream.RegisterWrite>)setup.Writes).Clear());
        var saved = setup.Writes.ToArray();
        stream.ServiceTimer(1, true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(saved, setup.Writes);
        Assert.Equal(5UL, setup.State.WriteOrdinal);
        Assert.Equal(0UL, initial.WriteOrdinal);
    }

    [Fact]
    public void UnknownCartridgesAndInvalidPublicInputsFailClosed()
    {
        var (catalog, rom) = Catalog();
        rom[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps3AudioCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3AudioCatalog.Load(new byte[32768], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => GbcThps3AudioCatalog.Load([], new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPackedStream(8));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadSequenceDescriptor(0x3D, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPrimaryTable(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadBlock(6, 253));
        Assert.Throws<ArgumentException>(() => GbcThps3WaveStream.Restore(catalog, new byte[7]));
        var stream = GbcThps3WaveStream.Restore(catalog, new byte[8]);
        Assert.Throws<InvalidDataException>(() =>
            GbcThps3WaveStream.Restore(catalog, stream.CaptureState() with { RomSha256 = "wrong" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.RequestStream(-1, 0, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.ServiceTimer(64, true, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            stream.ServiceTimer(1, true, new GbcThps3WaveStream.ExecutionBounds(0), TestContext.Current.CancellationToken));
    }

    private (GbcThps3AudioCatalog Catalog, byte[] Rom) Catalog()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 cartridge not available");
        var bytes = File.ReadAllBytes(path);
        return (GbcThps3AudioCatalog.Load(bytes), bytes);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Audio.json")));
    }

    private static string StateHex(GbcThps3WaveStream.Snapshot state)
    {
        return Convert.ToHexStringLower(state.NativeBytes.ToArray());
    }

    private static void EqualState(GbcThps3WaveStream.Snapshot expected, GbcThps3WaveStream.Snapshot actual)
    {
        Assert.Equal(expected.RomSha256, actual.RomSha256);
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
    }

    private static void CheckSource(GbcThps3AudioCatalog.SourceRange actual, JsonElement expected, byte[] rom)
    {
        Assert.Equal(expected.GetProperty("bank").GetInt32(), actual.Bank);
        Assert.Equal(expected.GetProperty("address").GetInt32(), actual.Address);
        Assert.Equal(expected.GetProperty("romOffset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Sha256, Hash(rom.AsSpan(actual.RomOffset, actual.Bytes).ToArray()));
    }

    private static void AssertRawWrites(JsonElement expected, IReadOnlyList<GbcThps3WaveStream.RegisterWrite> actual)
    {
        Assert.Equal(expected.GetArrayLength(), actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            Assert.Equal(expected[i][0].GetInt32(), actual[i].Register);
            Assert.Equal(expected[i][1].GetInt32(), actual[i].Value);
        }
    }

    private static void AssertNativeWrites(JsonElement expected, IReadOnlyList<GbcThps3WaveStream.RegisterWrite> actual)
    {
        Assert.Equal(expected.GetArrayLength(), actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            var row = expected[i];
            Assert.Equal(row.GetProperty("ordinal").GetUInt64(), actual[i].Ordinal);
            Assert.Equal(row.GetProperty("phase").GetString(), actual[i].Phase.ToString());
            Assert.Equal(row.GetProperty("codeBank").GetInt32(), actual[i].CodeBank);
            Assert.Equal(row.GetProperty("mappedBank").GetInt32(), actual[i].MappedBank);
            Assert.Equal(row.GetProperty("instructionAddress").GetInt32(), actual[i].InstructionAddress);
            Assert.Equal(row.GetProperty("register").GetInt32(), actual[i].Register);
            Assert.Equal(row.GetProperty("value").GetInt32(), actual[i].Value);
        }
    }

    private static string WriteHash(IReadOnlyList<GbcThps3WaveStream.RegisterWrite> writes)
    {
        var bytes = new byte[writes.Count * 3];
        for (var i = 0; i < writes.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 3, 2), writes[i].Register);
            bytes[i * 3 + 2] = writes[i].Value;
        }

        return Hash(bytes);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
