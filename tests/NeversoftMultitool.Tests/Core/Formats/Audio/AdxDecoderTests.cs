using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class AdxDecoderTests
{
    private const int HeaderSize = 18;
    private const int BlockSize = 18;
    private const int SamplesPerFrame = 32;
    private const int SampleRate = 44100;

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)2)]
    [InlineData((byte)8)]
    [InlineData(byte.MaxValue)]
    public void UnsupportedSampleWidth_IsRejectedBeforeCreatingWav(byte bitsPerSample)
    {
        var data = CreateAdx(true);
        data[6] = bitsPerSample;
        var outputDir = CreateTempPath();

        try
        {
            Assert.Null(AdxDecoder.Probe(data));

            var result = AdxDecoder.ConvertToWav(data, "unsupported-width", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal($"Unsupported ADX bits per sample: {bitsPerSample}", result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_DeclaredFrameWithoutPayload_FailsWithoutOutput()
    {
        var data = CreateAdx(false);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "truncated", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal(
                "ADX payload is truncated: header declares 32 samples per channel " +
                "requiring 18 bytes, but only 0 bytes are available.",
                result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
            Assert.False(File.Exists(Path.Combine(outputDir, "truncated.wav")));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_CompleteZeroFrame_WritesDeclaredSamples()
    {
        var data = CreateAdx(true);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "complete", outputDir);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(108, new FileInfo(Path.Combine(outputDir, "complete.wav")).Length);
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_DataOffsetInsideHeader_FailsWithoutOutput()
    {
        var data = CreateAdx(true);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), 0);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "bad-offset", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal("Invalid ADX data offset: 4", result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
            Assert.False(File.Exists(Path.Combine(outputDir, "bad-offset.wav")));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void Probe_CompleteFrameReportsDeclaredTimeline()
    {
        var probe = AdxDecoder.Probe(CreateAdx(true));

        Assert.NotNull(probe);
        Assert.Equal(SampleRate, probe.SampleRate);
        Assert.Equal(1, probe.Channels);
        Assert.Equal(SamplesPerFrame, probe.TotalSamples);
        Assert.Equal(SamplesPerFrame / (double)SampleRate, probe.DurationSeconds);
        Assert.Equal(probe.DurationSeconds, AudioDurationProbe.Probe("ADX", CreateAdx(true)));
    }

    [Fact]
    public void Probe_TruncatedDeclaredFrameReturnsNull()
    {
        Assert.Null(AdxDecoder.Probe(CreateAdx(false)));
    }

    /// <summary>Actual WAV conversion and raw writing preserve signed big-endian scale plus one and high-nibble-first order.</summary>
    /// <param name="storedScale">The signed big-endian scale stored before one packed sample byte.</param>
    /// <param name="firstSample">The independently calculated first PCM word.</param>
    /// <param name="secondSample">The independently calculated second PCM word.</param>
    [Theory]
    [InlineData((short)0x0102, (short)259, (short)1036)]
    [InlineData((short)-2, (short)-1, (short)-4)]
    [InlineData((short)-1, (short)0, (short)0)]
    [InlineData(short.MinValue, (short)-32767, short.MinValue)]
    public void PcmWritersPreserveSignedBigEndianScaleAndNibbleOrder(
        short storedScale, short firstSample, short secondSample)
    {
        var block = new byte[] { 0, 0, 0x12 };
        BinaryPrimitives.WriteInt16BigEndian(block, storedScale);
        var header = CreatePcmHeader(3, 1, 2);

        // With highpass zero the original coefficients are 8192/-4096:
        // the first code 1 gives scale, then code 2 gives four times scale.
        AssertConversionAndRawPcm(header, [block], [firstSample, secondSample]);
    }

    /// <summary>Prediction history crosses complete ADX blocks while the final declared sample count clips encoded padding.</summary>
    /// <param name="declaredSamples">The declared prefix of two complete encoded blocks.</param>
    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    public void PcmWritersRetainBlockHistoryAndClipFinalDeclaredSamples(int declaredSamples)
    {
        byte[][] blocks = [[0, 1, 0x12, 0xF0], [0, 0, 0x10, 0x80]];
        // At highpass zero, prediction is 2*hist1-hist2. The scales are 2
        // then 1; these fixed words were worked out directly from the codes.
        short[] expected = [2, 8, 12, 16, 21, 26, 23, 20];
        var header = CreatePcmHeader(4, 1, declaredSamples);

        AssertConversionAndRawPcm(header, blocks, expected[..declaredSamples]);
    }

    /// <summary>Both signed PCM16 endpoints saturate exactly and the clipped samples feed the next block's predictor history.</summary>
    /// <param name="negative">Whether the first block saturates at the negative endpoint.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PcmWritersClampTheFullSignedRangeAndRetainClampedHistory(bool negative)
    {
        byte[][] blocks = negative
            ? [[0x7F, 0xFF, 0x88], [0, 0, 0x77]]
            : [[0x7F, 0xFF, 0x77], [0, 0, 0x88]];
        short[] expected = negative
            ? [short.MinValue, short.MinValue, -32761, -32747]
            : [short.MaxValue, short.MaxValue, 32759, 32743];
        var header = CreatePcmHeader(3, 1, 4);

        AssertConversionAndRawPcm(header, blocks, expected);
    }

    /// <summary>Channel blocks interleave by sample with independent histories for stereo and more than two channels.</summary>
    /// <param name="channels">The independently authored channel count.</param>
    [Theory]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void PcmWritersInterleaveIndependentStereoAndMultichannelHistories(byte channels)
    {
        var blocks = new byte[channels * 2][];
        for (var channel = 0; channel < channels; channel++)
        {
            blocks[channel] = [0, 0, (byte)((channel + 1) << 4)];
            blocks[channels + channel] = [0, 0, 0];
        }
        short[] expected = channels == 2
            ? [1, 2, 2, 4, 3, 6, 4, 8]
            : [1, 2, 3, 2, 4, 6, 3, 6, 9, 4, 8, 12];
        var header = CreatePcmHeader(3, channels, 4);

        AssertConversionAndRawPcm(header, blocks, expected);
    }

    /// <summary>Even one declared sample requires every complete channel block before conversion can create output.</summary>
    /// <param name="channels">The number of complete channel blocks required by the header.</param>
    [Theory]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void ConvertToWav_OneByteShortFinalChannelBlock_FailsBeforeOutput(byte channels)
    {
        var header = CreatePcmHeader(3, channels, 1);
        var blocks = Enumerable.Range(0, channels).Select(_ => new byte[3]).ToArray();
        var bytes = CreateAdxPayload(header, blocks)[..^1];
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(bytes, "short-final-channel", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal($"ADX payload is truncated: header declares 1 samples per channel " +
                         $"requiring {channels * 3} bytes, but only {channels * 3 - 1} bytes are available.",
                result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    /// <summary>A virtual enormous declared timeline uses less than one MiB at the maximum block/channel geometry and cancels after real output.</summary>
    /// <param name="channels">The minimum or maximum encoded channel count.</param>
    [Theory]
    [InlineData((byte)1)]
    [InlineData(byte.MaxValue)]
    public void RawWriterBoundsHugeTimelineReadsAllocationAndCancellation(byte channels)
    {
        var warmupHeader = CreatePcmHeader(byte.MaxValue, channels, 1);
        using var warmup = new BinkProbeTestStream([], warmupHeader.DataOffset + byte.MaxValue * channels);
        AdxDecoder.WritePcm16(warmup, Stream.Null, warmupHeader, TestContext.Current.CancellationToken);

        // Even at 255 channels this remains inside the retained runtime PCM
        // output cap: 4,000,000 * 255 * 2 = 2,040,000,000 bytes.
        var header = CreatePcmHeader(byte.MaxValue, channels, 4_000_000);
        const int samplesPerBlock = (byte.MaxValue - 2) * 2;
        var blocksPerChannel = ((long)header.TotalSamples + samplesPerBlock - 1) / samplesPerBlock;
        var length = header.DataOffset + blocksPerChannel * header.ChannelCount * header.BlockSize;
        using var input = new BinkProbeTestStream([], length, maximumRead: 7);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new CancelAfterFirstWriteStream(cancellation);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var error = Assert.Throws<OperationCanceledException>(() =>
            AdxDecoder.WritePcm16(input, output, header, cancellation.Token));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.InRange(allocated, 0, 1024 * 1024 - 1);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.InRange(input.BytesRead, 1, 1024 * 1024 - 1);
        Assert.InRange(output.BytesWritten, 1, 1024 * 1024 - 1);
        Assert.False(input.Closed);
        Assert.False(output.Closed);
    }

    /// <summary>A valid virtual encoded extent exceeding the retained PCM cap fails after metadata with bounded allocation and no output.</summary>
    [Fact]
    public void ConvertPreparedToWav_OversizedPcmFailsBeforePayloadOrOutput()
    {
        var header = CreatePcmHeader(byte.MaxValue, byte.MaxValue, int.MaxValue);
        var prefix = CreateAdxPayload(header, []);
        const int samplesPerBlock = (byte.MaxValue - 2) * 2;
        var blocksPerChannel = ((long)header.TotalSamples + samplesPerBlock - 1) / samplesPerBlock;
        var length = header.DataOffset + blocksPerChannel * header.ChannelCount * header.BlockSize;
        using var input = new BinkProbeTestStream(prefix, length, maximumRead: 1)
        {
            FailAfterBytes = HeaderSize,
            ReadFailure = new IOException("ADX PCM output-cap validation must precede payload reads.")
        };
        var outputDir = CreateTempPath();

        try
        {
            var before = GC.GetAllocatedBytesForCurrentThread();

            var result = AdxDecoder.ConvertPreparedToWav(input, "oversized-pcm", outputDir,
                TestContext.Current.CancellationToken);

            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var pcmBytes = (long)header.TotalSamples * header.ChannelCount * sizeof(short);
            var expected = $"PCM16 payload requires {pcmBytes} bytes, exceeding the runtime byte-array limit. " +
                           "(Parameter 'samples')";
            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal(expected, result.ErrorMessage);
            Assert.Equal(HeaderSize, input.BytesRead);
            Assert.InRange(input.MaximumRequested, 1, HeaderSize);
            Assert.InRange(allocated, 0, 1024 * 1024 - 1);
            Assert.False(input.Closed);
            Assert.False(Directory.Exists(outputDir));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    /// <summary>A canceled raw writer preserves the caller token without touching or disposing either borrowed stream.</summary>
    [Fact]
    public void RawWriterPreCancellationLeavesBorrowedStreamsUntouched()
    {
        var header = CreatePcmHeader(3, 1, 1);
        var bytes = CreateAdxPayload(header, [[0, 0, 0x10]]);
        using var input = new BinkProbeTestStream(bytes, bytes.Length);
        using var output = new MemoryStream();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var error = Assert.Throws<OperationCanceledException>(() =>
            AdxDecoder.WritePcm16(input, output, header, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(0, output.Length);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>Runs the public converter and actual bounded raw writer against the same independently authored PCM words.</summary>
    /// <param name="header">The independent encoded geometry and predictor frequency.</param>
    /// <param name="blocks">The explicit encoded blocks ordered by block and then channel.</param>
    /// <param name="expected">The fixed hand-calculated interleaved PCM16 words.</param>
    private static void AssertConversionAndRawPcm(AdxHeader header, byte[][] blocks, short[] expected)
    {
        var bytes = CreateAdxPayload(header, blocks, trailingBytes: 19);
        using var directory = new AudioConversionTestDirectory();
        var result = AdxDecoder.ConvertToWav(bytes, "golden", directory.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        var wave = File.ReadAllBytes(Path.Combine(directory.Path, "golden.wav"));
        Assert.Equal(44 + expected.Length * sizeof(short), wave.Length);
        Assert.True(wave.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wave.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(20)));
        Assert.Equal(header.ChannelCount, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(header.SampleRate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(34)));
        Assert.True(wave.AsSpan(36, 4).SequenceEqual("data"u8));
        Assert.Equal(expected.Length * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
        AssertPcmWords(expected, wave.AsSpan(44));

        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1) { Position = 1 };
        using var output = new MemoryStream();

        AdxDecoder.WritePcm16(input, output, header, TestContext.Current.CancellationToken);

        AssertPcmWords(expected, output.ToArray());
        Assert.Equal(blocks.Sum(block => block.Length), input.BytesRead);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>Checks raw little-endian PCM words without implementing any ADX decoding math.</summary>
    /// <param name="expected">The independently authored PCM16 words.</param>
    /// <param name="actual">The actual writer or WAV data payload.</param>
    private static void AssertPcmWords(short[] expected, ReadOnlySpan<byte> actual)
    {
        Assert.Equal(expected.Length * sizeof(short), actual.Length);
        for (var sample = 0; sample < expected.Length; sample++)
        {
            Assert.Equal(expected[sample], BinaryPrimitives.ReadInt16LittleEndian(actual[(sample * sizeof(short))..]));
        }
    }

    /// <summary>Builds independently validated header geometry with a nondefault data offset and zero-frequency prediction.</summary>
    /// <param name="blockSize">The encoded per-channel block size, including its signed scale.</param>
    /// <param name="channels">The encoded channel count.</param>
    /// <param name="samples">The declared samples per channel.</param>
    /// <returns>The header passed directly to the real production raw writer.</returns>
    private static AdxHeader CreatePcmHeader(byte blockSize, byte channels, int samples) => new()
    {
        Encoding = 3,
        BlockSize = blockSize,
        BitsPerSample = 4,
        ChannelCount = channels,
        SampleRate = SampleRate,
        TotalSamples = samples,
        HighpassFrequency = 0,
        DataOffset = 36
    };

    /// <summary>Serializes an independent ADX header, opaque header gap, complete channel blocks and optional ignored tail.</summary>
    /// <param name="header">The independent encoded geometry.</param>
    /// <param name="blocks">The explicit encoded blocks ordered by block and then channel.</param>
    /// <param name="trailingBytes">Opaque bytes after all required encoded blocks.</param>
    /// <returns>The complete encoded fixture.</returns>
    private static byte[] CreateAdxPayload(AdxHeader header, byte[][] blocks, int trailingBytes = 0)
    {
        var data = new byte[header.DataOffset + blocks.Sum(block => block.Length) + trailingBytes];
        data.AsSpan().Fill(0xCC);
        BinaryPrimitives.WriteUInt16BigEndian(data, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)(header.DataOffset - 4));
        data[4] = header.Encoding;
        data[5] = header.BlockSize;
        data[6] = header.BitsPerSample;
        data[7] = header.ChannelCount;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)header.SampleRate);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), (uint)header.TotalSamples);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), (ushort)header.HighpassFrequency);
        var position = header.DataOffset;
        foreach (var block in blocks)
        {
            block.CopyTo(data.AsSpan(position));
            position += block.Length;
        }
        return data;
    }

    /// <summary>Counts the first real PCM output window and cancels without retaining the enormous virtual soundtrack.</summary>
    /// <param name="cancellation">The caller-owned cancellation source.</param>
    private sealed class CancelAfterFirstWriteStream(CancellationTokenSource cancellation) : Stream
    {
        /// <summary>The number of actual PCM bytes written before cancellation is observed.</summary>
        internal long BytesWritten { get; private set; }
        /// <summary>Whether the output's owner has closed it.</summary>
        internal bool Closed { get; private set; }
        /// <inheritdoc />
        public override bool CanRead => false;
        /// <inheritdoc />
        public override bool CanSeek => false;
        /// <inheritdoc />
        public override bool CanWrite => !Closed;
        /// <inheritdoc />
        public override long Length => BytesWritten;
        /// <inheritdoc />
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        /// <summary>Routes actual array writes through the same observed PCM window.</summary>
        /// <param name="buffer">The real writer's PCM array.</param>
        /// <param name="offset">The first written byte.</param>
        /// <param name="count">The written byte count.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        /// <summary>Counts one real output window and requests cancellation at that boundary.</summary>
        /// <param name="buffer">The borrowed PCM output window.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            BytesWritten += buffer.Length;
            cancellation.Cancel();
        }

        /// <inheritdoc />
        public override void Flush() { }
        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Records owner retirement so a decoder that closes borrowed output is observable.</summary>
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

    /// <summary>Builds the original complete or absent zero-valued encoded frame for existing admission regression cases.</summary>
    /// <param name="includeFrame">Whether the declared frame is physically present.</param>
    /// <returns>The unchanged small ADX fixture.</returns>
    private static byte[] CreateAdx(bool includeFrame)
    {
        var data = new byte[HeaderSize + (includeFrame ? BlockSize : 0)];
        BinaryPrimitives.WriteUInt16BigEndian(data, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), HeaderSize - 4);
        data[4] = 3;
        data[5] = BlockSize;
        data[6] = 4;
        data[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), SampleRate);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), SamplesPerFrame);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), 500);
        return data;
    }

    /// <summary>Chooses an absent isolated destination so validation-before-output behavior remains observable.</summary>
    /// <returns>The unique temporary conversion destination.</returns>
    private static string CreateTempPath()
    {
        return Path.Combine(
            Path.GetTempPath(),
            "NsMultitool_AdxDecoder_" + Guid.NewGuid().ToString("N"));
    }
}
