using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>
///     Pins the two Nintendo Nitro wave formats the DS carts use: <c>SWAV</c>
///     effects inside the GOB container and <c>STRM</c> music inside the cart's
///     <c>SDAT</c> sound archive.
///     The corpus checks lean on an identity the format itself asserts — a STRM's
///     block table has to reproduce its declared sample count, and a decoder has to
///     produce exactly that many frames — so a misread field cannot pass.
/// </summary>
public sealed class NdsAudioTests(TestPaths paths)
{
    private const string Sk8landBuild = "Tony Hawk's American Sk8land (2005-11-15, DS - Final)";
    private const string Sk8landRom = "Tony Hawk's American Sk8land (USA).nds";
    private const string SdatPath = "vvobj/generated/sound/sound_stream.sdat";

    [Fact]
    public void NitroAdpcm_UsesSeparateTruncatingDivisions()
    {
        // GBATEK divides the step by 8, 4, 2 and 1 separately, each truncating.
        // Nibble 7 (bits 1|2|4) with step 7: 7/8 + 7/4 + 7/2 + 7 = 0+1+3+7 = 11,
        // whereas the common "((n&7)*2+1)*step/8" one-liner gives 15*7/8 = 13.
        // The block header seeds predictor 0, index 0 (step 7).
        var block = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x07 };
        var samples = new short[2];
        Assert.Equal(2, NitroAdpcm.Decode(block, samples));
        Assert.Equal(11, samples[0]);
        Assert.NotEqual(13, samples[0]);
    }

    [Fact]
    public void NitroAdpcm_SaturatesAtPlusOrMinus0X7Fff()
    {
        // Seed the predictor near the ceiling with the largest step, then push up.
        var block = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(block, 0x7000u | (88u << 16));
        block[4] = 0x77; // two large positive nibbles
        block[5] = 0x77;
        var samples = new short[4];
        NitroAdpcm.Decode(block, samples);
        Assert.All(samples, s => Assert.InRange(s, (short)-0x7FFF, (short)0x7FFF));
        Assert.Equal(0x7FFF, samples[^1]);
    }

    [Fact]
    public void NitroAdpcm_BlockOfNBytesYieldsNMinusFourTimesTwoSamples()
    {
        Assert.Equal(1016, NitroAdpcm.SampleCount(512));
        Assert.Equal(0, NitroAdpcm.SampleCount(4));
        Assert.Equal(0, NitroAdpcm.SampleCount(0));
    }

    [Fact]
    public void SwavFile_RejectsAPayloadTheLoopWordsDoNotDescribe()
    {
        var swav = BuildSwav(32);
        // loopLength is in 32-bit words; claim one word too many.
        BinaryPrimitives.WriteUInt32LittleEndian(swav.AsSpan(16 + 8 + 8), 9);
        var ex = Assert.Throws<InvalidDataException>(() => SwavFile.Parse(swav));
        Assert.Contains("payload bytes", ex.Message, StringComparison.Ordinal);
        using var input = new SdatObservedStream(new SdatSparseStream(swav, swav.Length, 1));
        var streamError = Assert.Throws<InvalidDataException>(() =>
            SwavFile.ReadHeader(input, TestContext.Current.CancellationToken));
        Assert.Equal(ex.Message, streamError.Message);
        Assert.InRange(input.FurthestRead, 1, 36);
        Assert.False(input.Closed);
    }

    [Fact]
    public void SwavFile_ParsesAndDecodesASyntheticWave()
    {
        var swav = SwavFile.Parse(BuildSwav(32));
        Assert.Equal(NitroWaveType.Adpcm, swav.WaveType);
        Assert.Equal(22050, swav.SampleRate);
        Assert.Equal(32, swav.Payload.Length);
        Assert.Equal(NitroAdpcm.SampleCount(32), swav.Decode().Length);
    }

    /// <summary>Both actual PCM writers preserve independently calculated signed samples and loop metadata.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8)]
    [InlineData(NitroWaveType.Pcm16)]
    [InlineData(NitroWaveType.Adpcm)]
    public void PcmWritersPreserveIndependentGoldenSamples(NitroWaveType waveType)
    {
        var (payload, expected) = GoldenWave(waveType);
        // A larger Nitro header and unrelated trailing bytes are both accepted by
        // the legacy SWAV parser. The loop flag does not repeat or append audio.
        var swavBytes = BuildSwavWave(waveType, payload, dataBlockOffset: 32,
            trailingBytes: 19, loops: true, loopStartWords: 1);
        using var swavInput = new SdatObservedStream(new SdatSparseStream(swavBytes, swavBytes.Length, 1));
        using var swavOutput = new MemoryStream();
        var swav = SwavFile.Parse(swavBytes);
        var swavHeader = SwavFile.ReadHeader(swavInput, TestContext.Current.CancellationToken);

        SwavFile.WritePcm16(swavInput, swavOutput, swavHeader, TestContext.Current.CancellationToken);

        Assert.Equal(waveType, swavHeader.WaveType);
        Assert.True(swavHeader.Loops);
        Assert.Equal(swav.SampleRate, swavHeader.SampleRate);
        Assert.Equal(swav.LoopStartWords, swavHeader.LoopStartWords);
        Assert.Equal(swav.LoopLengthWords, swavHeader.LoopLengthWords);
        Assert.Equal(52, swavHeader.DataOffset);
        Assert.Equal(payload.Length, swavHeader.PayloadBytes);
        Assert.Equal(expected.LongLength, swavHeader.SampleCount);
        Assert.Equal(expected, swav.Decode());
        AssertPcm(expected, swavOutput.ToArray());
        Assert.False(swavInput.Closed);
        Assert.True(swavOutput.CanWrite);
        Assert.Equal(52 + payload.Length, swavInput.FurthestRead);

        var strmBytes = BuildStrm(waveType, [payload], 1, payload.Length,
            expected.Length, payload.Length, expected.Length, loops: true, trailingBytes: 19);
        using var strmInput = new SdatObservedStream(new SdatSparseStream(strmBytes, strmBytes.Length, 1));
        using var strmOutput = new MemoryStream();
        var strm = StrmFile.Parse(strmBytes);
        var strmHeader = StrmFile.ReadHeader(strmInput, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(strmInput, strmOutput, strmHeader, TestContext.Current.CancellationToken);

        Assert.Equal(strm.WaveType, strmHeader.WaveType);
        Assert.True(strmHeader.Loops);
        Assert.Equal(strm.Channels, strmHeader.Channels);
        Assert.Equal(strm.SampleRate, strmHeader.SampleRate);
        Assert.Equal(strm.SampleCount, strmHeader.SampleCount);
        Assert.Equal(strm.DataOffset, strmHeader.DataOffset);
        Assert.Equal(strm.BlockCount, strmHeader.BlockCount);
        Assert.Equal(strm.BlockLength, strmHeader.BlockLength);
        Assert.Equal(strm.SamplesPerBlock, strmHeader.SamplesPerBlock);
        Assert.Equal(strm.LastBlockLength, strmHeader.LastBlockLength);
        Assert.Equal(strm.LastBlockSamples, strmHeader.LastBlockSamples);
        Assert.Equal(expected, strm.Decode());
        AssertPcm(expected, strmOutput.ToArray());
        Assert.False(strmInput.Closed);
        Assert.True(strmOutput.CanWrite);
        Assert.Equal(0x50 + payload.Length, strmInput.FurthestRead);
    }

    /// <summary>Stereo channel blocks remain interleaved by frame, and every ADPCM block seeds its own predictor.</summary>
    [Fact]
    public void StrmWriterInterleavesStereoAndResetsAdpcmAtEveryBlock()
    {
        // At index zero, 0x87 gives predictor +11, then +9. The final block
        // declares one frame, so its high nibble must not become an extra frame.
        byte[][] blocks =
        [
            [0, 0, 0, 0, 0x87],
            [100, 0, 0, 0, 0x87],
            [0x9C, 0xFF, 0, 0, 0x87],
            [0xE8, 3, 0, 0, 0x87]
        ];
        short[] expected = [11, 111, 9, 109, -89, 1011];
        var bytes = BuildStrm(NitroWaveType.Adpcm, blocks, 2, 5, 2, 5, 1);
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 1));
        using var output = new MemoryStream();
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        Assert.Equal(expected, StrmFile.Parse(bytes).Decode());
        AssertPcm(expected, output.ToArray());
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>SWAV decoding crosses many fixed windows without changing samples or reading beyond its DATA payload.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8)]
    [InlineData(NitroWaveType.Pcm16)]
    [InlineData(NitroWaveType.Adpcm)]
    public void SwavWriterMatchesArrayDecoderAcrossManyWindows(NitroWaveType waveType)
    {
        var payload = CreateWavePayload(waveType, 131_084, 7);
        var bytes = BuildSwavWave(waveType, payload, dataBlockOffset: 48, trailingBytes: 31);
        var expected = SwavFile.Parse(bytes).Decode();
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 257));
        using var output = new MemoryStream();
        var header = SwavFile.ReadHeader(input, TestContext.Current.CancellationToken);

        SwavFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        AssertPcm(expected, output.ToArray());
        Assert.Equal(68 + payload.Length, input.FurthestRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>Authored blocks larger than a conversion window preserve mono/stereo layout and per-block codec history.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="channels">The number of independently stored channel blocks.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8, 1)]
    [InlineData(NitroWaveType.Pcm8, 2)]
    [InlineData(NitroWaveType.Pcm16, 1)]
    [InlineData(NitroWaveType.Pcm16, 2)]
    [InlineData(NitroWaveType.Adpcm, 1)]
    [InlineData(NitroWaveType.Adpcm, 2)]
    public void StrmWriterMatchesArrayDecoderAcrossChannelAndBlockWindows(NitroWaveType waveType, int channels)
    {
        const int blockLength = 65_543;
        const int lastBlockLength = 17;
        var blocks = new byte[3 * channels][];
        for (var block = 0; block < 3; block++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                blocks[block * channels + channel] = CreateWavePayload(waveType,
                    block == 2 ? lastBlockLength : blockLength, block * channels + channel + 1);
            }
        }
        var bytes = BuildStrm(waveType, blocks, channels, blockLength,
            EncodedSampleCount(waveType, blockLength), lastBlockLength,
            EncodedSampleCount(waveType, lastBlockLength) - 1);
        var expected = StrmFile.Parse(bytes).Decode();
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 257));
        using var output = new MemoryStream();
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        AssertPcm(expected, output.ToArray());
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>Odd PCM16 block tails are discarded independently for each channel and missing declared frames become zeroes.</summary>
    [Fact]
    public void StrmWriterDropsOddPcm16BytesAndZeroFillsDeclaredFrames()
    {
        byte[][] blocks =
        [
            [0x34, 0x12, 0x78, 0x56, 0xCC],
            [0xFE, 0xFF, 0, 0x80, 0xDD],
            [0xAB, 0, 0xEE],
            [0x34, 0x12, 0xFF]
        ];
        var bytes = BuildStrm(NitroWaveType.Pcm16, blocks, 2, 5, 4, 3, 3)[..^1];
        short[] expected = [0x1234, -2, 0x5678, short.MinValue, 0, 0, 0, 0, 0xAB, 0x1234, 0, 0, 0, 0];
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 1));
        using var output = new MemoryStream();
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        Assert.Equal(expected, StrmFile.Parse(bytes).Decode());
        AssertPcm(expected, output.ToArray());
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>The legacy one-byte-short final-block allowance preserves available samples and zero-fill for every codec.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="channels">The number of independently stored channel blocks.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8, 1)]
    [InlineData(NitroWaveType.Pcm8, 2)]
    [InlineData(NitroWaveType.Pcm16, 1)]
    [InlineData(NitroWaveType.Pcm16, 2)]
    [InlineData(NitroWaveType.Adpcm, 1)]
    [InlineData(NitroWaveType.Adpcm, 2)]
    public void StrmWriterPreservesTheOneByteShortFinalBlockPolicy(NitroWaveType waveType, int channels)
    {
        const int blockLength = 7;
        var blocks = Enumerable.Range(1, channels * 2)
            .Select(seed => CreateWavePayload(waveType, blockLength, seed)).ToArray();
        var samples = EncodedSampleCount(waveType, blockLength) + 2;
        var bytes = BuildStrm(waveType, blocks, channels, blockLength, samples, blockLength, samples)[..^1];
        var expected = StrmFile.Parse(bytes).Decode();
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 1));
        using var output = new MemoryStream();
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        AssertPcm(expected, output.ToArray());
        Assert.Equal(samples * 2 * channels * sizeof(short), output.Length);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
        using var tooShort = new MemoryStream(bytes[..^1], writable: false);
        Assert.Throws<InvalidDataException>(() =>
            StrmFile.ReadHeader(tooShort, TestContext.Current.CancellationToken));
    }

    /// <summary>Ignored Nitro BOM/version/file-size/block-count and DATA magic fields do not gain new stream-only restrictions.</summary>
    [Fact]
    public void StrmHeaderRetainsLegacyIgnoredFileHeaderAndDataMarkers()
    {
        var bytes = BuildStrm(NitroWaveType.Pcm8, [[0x80, 0x7F]], 1, 2, 2, 2, 2);
        bytes.AsSpan(4, 8).Fill(0xA5);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), 0);
        "JUNK"u8.CopyTo(bytes.AsSpan(0x48));
        var expected = StrmFile.Parse(bytes).Decode();
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 1));
        using var output = new MemoryStream();
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);

        StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        AssertPcm(expected, output.ToArray());
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>SWAV working storage stays bounded for a virtual 128 MiB payload, with cancellation after its first output window.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8)]
    [InlineData(NitroWaveType.Pcm16)]
    [InlineData(NitroWaveType.Adpcm)]
    public void SwavWriterBoundsPayloadReadsAllocationAndCancellation(NitroWaveType waveType)
    {
        var warmupBytes = BuildSwavWave(waveType, new byte[8]);
        using var warmup = new MemoryStream(warmupBytes, writable: false);
        var warmupHeader = SwavFile.ReadHeader(warmup, TestContext.Current.CancellationToken);
        SwavFile.WritePcm16(warmup, Stream.Null, warmupHeader, TestContext.Current.CancellationToken);

        const int payloadBytes = 128 * 1024 * 1024;
        var prefix = BuildSwavWave(waveType, new byte[8]);
        var length = 36L + payloadBytes;
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(8), (uint)length);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(20), payloadBytes + 20);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(32), payloadBytes / 4);
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length, 257));
        var header = SwavFile.ReadHeader(input, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new CancelAfterWriteStream(cancellation);
        var bytesBefore = input.BytesRead;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var error = Assert.Throws<OperationCanceledException>(() =>
            SwavFile.WritePcm16(input, output, header, cancellation.Token));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.InRange(allocated, 0, 256 * 1024);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.InRange(input.BytesRead - bytesBefore, 1, 256 * 1024);
        Assert.InRange(output.BytesWritten, 1, 64 * 1024);
        Assert.False(input.Closed);
        Assert.False(output.Closed);
    }

    /// <summary>Stereo cursors seek across huge authored channel blocks while allocation and reads remain fixed at window scale.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8)]
    [InlineData(NitroWaveType.Pcm16)]
    [InlineData(NitroWaveType.Adpcm)]
    public void StrmWriterBoundsAuthoredBlockReadsAllocationAndCancellation(NitroWaveType waveType)
    {
        var warmupBytes = BuildStrm(waveType, [new byte[8], new byte[8]], 2, 8,
            EncodedSampleCount(waveType, 8), 8, EncodedSampleCount(waveType, 8));
        using var warmup = new MemoryStream(warmupBytes, writable: false);
        var warmupHeader = StrmFile.ReadHeader(warmup, TestContext.Current.CancellationToken);
        StrmFile.WritePcm16(warmup, Stream.Null, warmupHeader, TestContext.Current.CancellationToken);

        const int blockLength = 128 * 1024 * 1024;
        var samples = EncodedSampleCount(waveType, blockLength);
        var prefix = BuildStrm(waveType, [new byte[4], new byte[4]], 2, 4, 0, 4, 0);
        var length = 0x50L + blockLength * 2L;
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(8), (uint)length);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x24), (uint)samples);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x30), blockLength);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x34), (uint)samples);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x38), blockLength);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x3C), (uint)samples);
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length, 257));
        var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new CancelAfterWriteStream(cancellation);
        var bytesBefore = input.BytesRead;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var error = Assert.Throws<OperationCanceledException>(() =>
            StrmFile.WritePcm16(input, output, header, cancellation.Token));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.InRange(allocated, 0, 256 * 1024);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.InRange(input.BytesRead - bytesBefore, 1, 256 * 1024);
        Assert.InRange(output.BytesWritten, 1, 64 * 1024);
        Assert.True(input.FurthestRead > 0x50L + blockLength);
        Assert.False(input.Closed);
        Assert.False(output.Closed);
    }

    /// <summary>All 335 retained GOB waves preserve their legacy PCM through the real bounded SWAV writer.</summary>
    [CorpusFact]
    public void RealCart_DecodesEverySwavInTheGobContainer()
    {
        var romPath = paths.FindSampleFile(Sk8landBuild, Sk8landRom);
        Assert.SkipWhen(romPath == null, "Sk8land ROM sample not available");

        using var cart = ArchiveFileSystem.TryOpen(romPath);
        using var gob = cart!.TryOpenNested(cart.FindByPath("vvobj/generated/gob/main.gob")!);
        Assert.NotNull(gob);

        var waves = 0;
        var samples = 0L;
        foreach (var entry in gob.Entries)
        {
            if (!entry.Name.EndsWith(".swav", StringComparison.Ordinal))
            {
                continue;
            }

            var bytes = gob.ReadEntry(entry);
            var swav = SwavFile.Parse(bytes);
            // The whole corpus is wave type 2 at a sane rate.
            Assert.Equal(NitroWaveType.Adpcm, swav.WaveType);
            Assert.InRange(swav.SampleRate, 8000, 48000);
            var decoded = swav.Decode();
            Assert.NotEmpty(decoded);
            using var input = new MemoryStream(bytes, writable: false);
            using var output = new MemoryStream();
            var header = SwavFile.ReadHeader(input, TestContext.Current.CancellationToken);
            SwavFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);
            AssertPcm(decoded, output.ToArray());
            waves++;
            samples += decoded.Length;
        }

        Assert.Equal(335, waves);
        Assert.Equal(8_447_968, samples);
    }

    /// <summary>All 30 named retained SDAT tracks preserve declared length and legacy PCM through the real bounded STRM writer.</summary>
    [CorpusFact]
    public void RealCart_SdatHoldsThirtyNamedStrmTracksThatDecodeToTheirDeclaredLength()
    {
        var romPath = paths.FindSampleFile(Sk8landBuild, Sk8landRom);
        Assert.SkipWhen(romPath == null, "Sk8land ROM sample not available");

        using var cart = ArchiveFileSystem.TryOpen(romPath);
        var sdatEntry = cart!.FindByPath(SdatPath);
        Assert.NotNull(sdatEntry);

        var sdat = cart.ReadEntry(sdatEntry);
        Assert.True(SdatArchive.IsSdat(sdat));

        var members = SdatArchive.BuildFileList(sdat);
        Assert.Equal(30, members.Count);
        Assert.All(members, m => Assert.Equal("strm", m.Directory));
        Assert.All(members, m => Assert.EndsWith(".strm", m.Name, StringComparison.Ordinal));
        // Names come from the archive's own SYMB block, not from ordinals.
        Assert.Contains(members, m => m.Name == "STRM_CALIFORNIA.strm");
        Assert.Contains(members, m => m.Name == "STRM_DRUMS_OF_FIRE.strm");

        var totalSamples = 0L;
        foreach (var member in members)
        {
            var bytes = sdat.AsSpan((int)member.Offset, (int)member.Size).ToArray();
            var strm = StrmFile.Parse(bytes);
            Assert.Equal(NitroWaveType.Adpcm, strm.WaveType);
            Assert.Equal(1, strm.Channels);
            // Parse already enforces the block-table identity; decoding has to
            // produce exactly the sample count the header declares.
            var decoded = strm.Decode();
            Assert.Equal(strm.SampleCount * strm.Channels, decoded.Length);
            using var input = new MemoryStream(bytes, writable: false);
            using var output = new MemoryStream();
            var header = StrmFile.ReadHeader(input, TestContext.Current.CancellationToken);
            StrmFile.WritePcm16(input, output, header, TestContext.Current.CancellationToken);
            AssertPcm(decoded, output.ToArray());
            totalSamples += strm.SampleCount;
        }

        Assert.Equal(79_347_626, totalSamples);
    }

    /// <summary>
    ///     A cart's audio is reachable by BROWSING it, not only by extracting it
    ///     first. Both wave families live one level down — the effects inside the
    ///     <c>.gob</c>, the soundtrack inside the <c>.sdat</c> — so anything that
    ///     walks only the cart's own file table finds nothing at all, which is
    ///     exactly what the Audio tab did.
    /// </summary>
    [CorpusFact]
    public void RealCart_NestedOpenReachesBothTheGobWavesAndTheSdatTracks()
    {
        var romPath = paths.FindSampleFile(Sk8landBuild, Sk8landRom);
        Assert.SkipWhen(romPath == null, "Sk8land ROM sample not available");

        using var cart = ArchiveFileSystem.TryOpen(romPath);
        Assert.NotNull(cart);

        var waves = 0;
        var tracks = 0;
        foreach (var entry in cart.Entries)
        {
            using var nested = cart.TryOpenNested(entry);
            if (nested == null)
            {
                continue;
            }

            foreach (var member in nested.Entries)
            {
                if (member.Name.EndsWith(".swav", StringComparison.Ordinal))
                {
                    waves++;
                }
                else if (member.Name.EndsWith(".strm", StringComparison.Ordinal))
                {
                    tracks++;
                }
            }
        }

        Assert.Equal(335, waves);
        Assert.Equal(30, tracks);
    }

    /// <summary>Returns fixed independent PCM8/PCM16 edge samples and the established low-nibble-first ADPCM regression.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <returns>The encoded payload and its hand-calculated PCM16 words.</returns>
    private static (byte[] Payload, short[] Samples) GoldenWave(NitroWaveType waveType) => waveType switch
    {
        NitroWaveType.Pcm8 => ([0x80, 0xFF, 0, 0x7F], [short.MinValue, -256, 0, 32512]),
        NitroWaveType.Pcm16 => ([0, 0x80, 0xFF, 0x7F], [short.MinValue, short.MaxValue]),
        NitroWaveType.Adpcm => ([0, 0, 0, 0, 0x87, 0, 0, 0], [11, 9, 10, 11, 12, 13, 14, 15]),
        _ => throw new ArgumentOutOfRangeException(nameof(waveType))
    };

    /// <summary>Checks raw little-endian PCM words without sharing any audio decoding implementation.</summary>
    /// <param name="expected">The independently authored or legacy-decoded sample words.</param>
    /// <param name="actual">The real writer's complete raw PCM output.</param>
    private static void AssertPcm(short[] expected, byte[] actual)
    {
        Assert.Equal(expected.LongLength * sizeof(short), actual.LongLength);
        for (var sample = 0; sample < expected.Length; sample++)
        {
            Assert.Equal(expected[sample], BinaryPrimitives.ReadInt16LittleEndian(actual.AsSpan(sample * sizeof(short))));
        }
    }

    /// <summary>Generates deterministic channel-distinct encoded bytes and an explicit valid ADPCM predictor header.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="length">The authored per-channel byte extent.</param>
    /// <param name="seed">The channel/block discriminator.</param>
    /// <returns>The encoded fixture payload.</returns>
    private static byte[] CreateWavePayload(NitroWaveType waveType, int length, int seed)
    {
        var payload = new byte[length];
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] = unchecked((byte)(index * 37 + seed * 11));
        }
        if (waveType == NitroWaveType.Adpcm && length >= 4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)(ushort)(seed * 97) | ((uint)(seed % 89) << 16));
        }
        return payload;
    }

    /// <summary>Computes fixture sample geometry from the independently authored encoded byte count.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="length">The authored per-channel byte extent.</param>
    /// <returns>The complete samples represented by those bytes.</returns>
    private static int EncodedSampleCount(NitroWaveType waveType, int length) => waveType switch
    {
        NitroWaveType.Pcm8 => length,
        NitroWaveType.Pcm16 => length / 2,
        NitroWaveType.Adpcm => Math.Max(0, length - 4) * 2,
        _ => throw new ArgumentOutOfRangeException(nameof(waveType))
    };

    /// <summary>Builds a SWAV with independently placed DATA, loop-word geometry, and optional unrelated trailing bytes.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="payload">The complete word-aligned encoded payload.</param>
    /// <param name="dataBlockOffset">The absolute DATA block coordinate.</param>
    /// <param name="trailingBytes">Bytes outside DATA that conversion must ignore.</param>
    /// <param name="loops">The stored loop metadata flag.</param>
    /// <param name="loopStartWords">The stored loop start in 32-bit words.</param>
    /// <returns>The complete synthetic SWAV.</returns>
    private static byte[] BuildSwavWave(NitroWaveType waveType, byte[] payload, int dataBlockOffset = 16,
        int trailingBytes = 0, bool loops = false, int loopStartWords = 0)
    {
        var blockSize = 20 + payload.Length;
        var file = new byte[dataBlockOffset + blockSize + trailingBytes];
        file.AsSpan().Fill(0xA5);
        "SWAV"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 0xFEFF);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), 0x0100);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)file.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), (ushort)dataBlockOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(14), 1);
        "DATA"u8.CopyTo(file.AsSpan(dataBlockOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(dataBlockOffset + 4), (uint)blockSize);
        var info = file.AsSpan(dataBlockOffset + 8, 12);
        info.Clear();
        info[0] = (byte)waveType;
        info[1] = loops ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(info[2..], 22050);
        BinaryPrimitives.WriteUInt16LittleEndian(info[4..], 760);
        BinaryPrimitives.WriteUInt16LittleEndian(info[6..], (ushort)loopStartWords);
        BinaryPrimitives.WriteUInt32LittleEndian(info[8..], (uint)(payload.Length / 4 - loopStartWords));
        payload.CopyTo(file.AsSpan(dataBlockOffset + 20));
        return file;
    }

    /// <summary>Builds explicit channel blocks under independently authored STRM sample/block geometry.</summary>
    /// <param name="waveType">The encoded Nitro sample representation.</param>
    /// <param name="channelBlocks">Blocks ordered by block number and then channel.</param>
    /// <param name="channels">The stored mono/stereo channel count.</param>
    /// <param name="blockLength">The ordinary per-channel byte stride.</param>
    /// <param name="samplesPerBlock">The ordinary declared frame count.</param>
    /// <param name="lastBlockLength">The final per-channel byte stride.</param>
    /// <param name="lastBlockSamples">The final declared frame count.</param>
    /// <param name="loops">The stored loop metadata flag.</param>
    /// <param name="trailingBytes">Bytes after the audio region that conversion must ignore.</param>
    /// <returns>The complete synthetic STRM.</returns>
    private static byte[] BuildStrm(NitroWaveType waveType, byte[][] channelBlocks, int channels,
        int blockLength, int samplesPerBlock, int lastBlockLength, int lastBlockSamples,
        bool loops = false, int trailingBytes = 0)
    {
        const int dataOffset = 0x50;
        var blockCount = channelBlocks.Length / channels;
        var encodedBytes = channelBlocks.Sum(block => block.Length);
        var file = new byte[dataOffset + encodedBytes + trailingBytes];
        "STRM"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 0xFEFF);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), 0x0100);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)file.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(14), 2);
        "HEAD"u8.CopyTo(file.AsSpan(16));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 0x38);
        file[0x18] = (byte)waveType;
        file[0x19] = loops ? (byte)1 : (byte)0;
        file[0x1A] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x1C), 22050);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x24),
            (uint)((blockCount - 1) * samplesPerBlock + lastBlockSamples));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x28), dataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x2C), (uint)blockCount);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x30), (uint)blockLength);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x34), (uint)samplesPerBlock);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x38), (uint)lastBlockLength);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C), (uint)lastBlockSamples);
        "DATA"u8.CopyTo(file.AsSpan(dataOffset - 8));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(dataOffset - 4), (uint)(8 + encodedBytes));
        var position = dataOffset;
        foreach (var block in channelBlocks)
        {
            block.CopyTo(file.AsSpan(position));
            position += block.Length;
        }
        file.AsSpan(position).Fill(0x77);
        return file;
    }

    /// <summary>Records the first real PCM output window and requests cancellation without retaining soundtrack bytes.</summary>
    /// <param name="cancellation">The caller-owned conversion cancellation source.</param>
    private sealed class CancelAfterWriteStream(CancellationTokenSource cancellation) : Stream
    {
        /// <summary>The number of real PCM bytes delivered before cancellation is observed.</summary>
        internal long BytesWritten { get; private set; }
        /// <summary>Whether the test owner has closed the output.</summary>
        internal bool Closed { get; private set; }
        /// <summary>The output never supports reads.</summary>
        public override bool CanRead => false;
        /// <summary>The output requires no seeking.</summary>
        public override bool CanSeek => false;
        /// <summary>The borrowed output remains writable until its owner closes it.</summary>
        public override bool CanWrite => !Closed;
        /// <summary>The delivered PCM byte count.</summary>
        public override long Length => BytesWritten;
        /// <summary>The delivered PCM coordinate; seeking is unsupported.</summary>
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        /// <summary>Routes array output through the observed span path.</summary>
        /// <param name="buffer">The delivered PCM array.</param>
        /// <param name="offset">The first delivered byte.</param>
        /// <param name="count">The delivered byte count.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        /// <summary>Counts one actual output window and cancels the caller token at that boundary.</summary>
        /// <param name="buffer">The real writer's borrowed PCM window.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            BytesWritten += buffer.Length;
            cancellation.Cancel();
        }

        /// <summary>Performs no work for the counting output.</summary>
        public override void Flush() { }
        /// <summary>Rejects reads from output.</summary>
        /// <param name="buffer">The unsupported destination.</param>
        /// <param name="offset">The unsupported destination start.</param>
        /// <param name="count">The unsupported request size.</param>
        /// <returns>No result because reading is unsupported.</returns>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>Rejects output seeking.</summary>
        /// <param name="offset">The unsupported displacement.</param>
        /// <param name="origin">The unsupported origin.</param>
        /// <returns>No result because seeking is unsupported.</returns>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>Rejects changing the delivered extent.</summary>
        /// <param name="value">The unsupported extent.</param>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Records only owner retirement so writer lifetime violations remain observable.</summary>
        /// <param name="disposing">Whether managed retirement is requested.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Closed = true;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Minimal SWAV: 16-byte file header + DATA block + ADPCM payload.</summary>
    /// <param name="payloadBytes">The word-aligned encoded payload size.</param>
    /// <returns>The complete synthetic ADPCM SWAV.</returns>
    private static byte[] BuildSwav(int payloadBytes)
    {
        var dataBlock = 8 + 12 + payloadBytes;
        var file = new byte[16 + dataBlock];
        "SWAV"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 0xFEFF);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), 0x0100);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)file.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(14), 1);

        "DATA"u8.CopyTo(file.AsSpan(16));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)dataBlock);
        file[24] = (byte)NitroWaveType.Adpcm;
        file[25] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 22050);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(28), 760);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(30), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), (uint)(payloadBytes / 4));
        return file;
    }
}
