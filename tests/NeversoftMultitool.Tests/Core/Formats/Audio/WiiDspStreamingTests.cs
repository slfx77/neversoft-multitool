using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class WiiDspStreamingTests(ITestOutputHelper outputLog)
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(97)]
    [InlineData(65536)]
    public void WriteWave_ShortNonSeekableReadsPreserveHistoriesFramesAndFinalSampleCount(int maximumRead)
    {
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        var original = encoded.ToArray();
        using var input = new WiiDspObservedInput(encoded, maximumRead);
        using var output = new MemoryStream();

        var probe = WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken);

        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm), output.ToArray());
        Assert.Equal(expectedPcm, WiiDspAudio.Decode(encoded, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(WiiDspAudio.Probe(encoded, cancellationToken: TestContext.Current.CancellationToken), probe);
        Assert.Equal(31, probe.SampleCount);
        Assert.Equal(32000, probe.SampleRate);
        Assert.True(probe.IsLooping); // Metadata only: the one-pass WAV has no invented smpl chunk.
        Assert.Equal(31d / 32000, probe.DurationSeconds, 12);
        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.True(input.EndOfStreamReads > 0);
        Assert.False(input.IsDisposed);
        Assert.True(output.CanWrite);
        Assert.Equal(original, encoded);
    }

    [Fact]
    public void WriteWave_ConsumesCurrentInputPositionAndAppendsAtCurrentDestinationPosition()
    {
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        using var input = new MemoryStream([0xA1, 0xB2, 0xC3, .. encoded], false);
        input.Position = 3;
        using var output = new MemoryStream();
        output.Write([0x12, 0x34]);

        WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 0x12, 0x34 }.Concat(WiiDspStreamingFixture.ExpectedWave(expectedPcm)),
            output.ToArray());
        Assert.Equal(input.Length, input.Position);
        Assert.True(input.CanRead);
        Assert.True(output.CanWrite);
    }

    [Theory]
    [InlineData(7, 32767, 16384, 8192)]
    [InlineData(-8, -32768, -16384, -8192)]
    public void WriteWave_UsesWideRoundedArithmeticAndClampedHistoryFeedback(
        int nibble, short first, short second, short third)
    {
        var encoded = WiiDspStreamingFixture.BuildRepeated(3);
        encoded[0x60] = 0x1F;
        encoded[0x61] = (byte)((nibble & 15) << 4);
        encoded.AsSpan(0x62).Clear();
        BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(0x3E), 0x1F);
        BinaryPrimitives.WriteInt16BigEndian(encoded.AsSpan(0x20), 1024);
        using var input = new WiiDspObservedInput(encoded, 1);
        using var output = new MemoryStream();

        WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken);

        short[] expected = [first, second, third];
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expected), output.ToArray());
        Assert.Equal(expected, WiiDspAudio.Decode(encoded, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WriteWave_PreservesPredictorHistoryAcrossMultiple512FrameOutputBlocks()
    {
        const int sampleCount = 20000;
        var encoded = WiiDspStreamingFixture.BuildRepeated(sampleCount);
        BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(0x3E), 0x10);
        BinaryPrimitives.WriteInt16BigEndian(encoded.AsSpan(0x20), 2048);
        BinaryPrimitives.WriteInt16BigEndian(encoded.AsSpan(0x40), -1234);
        for (var offset = WiiDspAudio.HeaderSize; offset < encoded.Length; offset += 8)
        {
            encoded[offset] = 0x10;
        }
        // Q11 c1=1, nibble=1, scale=1: sample[n] = -1234 + n + 1.
        // This unsaturated closed-form ramp crosses both 7168 and 14336 samples.
        var expected = Enumerable.Range(-1233, sampleCount).Select(static value => (short)value).ToArray();
        var original = encoded.ToArray();
        using var input = new WiiDspObservedInput(encoded, 777);
        using var output = new MemoryStream();

        WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken);

        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expected), output.ToArray());
        Assert.Equal(expected, WiiDspAudio.Decode(encoded, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(original, encoded);
    }

    [Fact]
    public void WriteWave_EveryTruncatedPrefixAndTrailingByteIsRejectedWithoutClosingCallerStreams()
    {
        var encoded = WiiDspStreamingFixture.BuildTransitions(out _);
        for (var length = 0; length < encoded.Length; length++)
        {
            using var input = new WiiDspObservedInput(encoded[..length], 3);
            using var output = new MemoryStream();
            AssertMalformed(Record.Exception(() => WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken)));
            Assert.False(input.IsDisposed);
            Assert.True(output.CanWrite);
        }

        using var extendedInput = new WiiDspObservedInput([.. encoded, 0], 7);
        using var extendedOutput = new MemoryStream();
        AssertMalformed(Record.Exception(() => WiiDspAudio.WriteWave(extendedOutput, extendedInput, TestContext.Current.CancellationToken)));
        Assert.False(extendedInput.IsDisposed);
        Assert.True(extendedOutput.CanWrite);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void WriteWave_RejectsMalformedHeaderOrLaterPredictor(int variant)
    {
        var encoded = WiiDspStreamingFixture.BuildTransitions(out _);
        switch (variant)
        {
            case 0: encoded[0x60 + 8] = 0x80; break;
            case 1: encoded[0x3F] ^= 1; break;
            case 2: encoded[7] ^= 1; break;
            case 3: BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(8), 0); break;
            default: encoded[0x0F] = 1; break;
        }

        using var input = new WiiDspObservedInput(encoded, 3);
        using var output = new MemoryStream();

        AssertMalformed(Record.Exception(() => WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken)));

        Assert.Null(WiiDspAudio.Probe(encoded, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PreCanceled_ProbeDecodeAndWriterPerformNoStreamIo()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var input = new WiiDspObservedInput([], afterRead: () =>
            throw new InvalidOperationException("Canceled writer must not read"));
        using var output = new WiiDspObservedOutput(afterPcmWrite: () =>
            throw new InvalidOperationException("Canceled writer must not write"));

        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.Probe(ReadOnlySpan<byte>.Empty,
            cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.Decode(ReadOnlySpan<byte>.Empty,
            cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.Probe("missing-input-for-precancellation",
            cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.WriteWave(output, input,
            cancellation.Token));

        Assert.Equal(0, input.ReadCalls);
        Assert.Equal(0, output.BytesWritten);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteWave_CancellationDuringInputReadWinsOverAccompanyingIoError(bool throwIo)
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new WiiDspObservedInput(WiiDspStreamingFixture.BuildRepeated(10000), 8,
            () =>
            {
                cancellation.Cancel();
                if (throwIo)
                {
                    throw new IOException("read canceled while device failed");
                }
            });
        using var output = new WiiDspObservedOutput();

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WiiDspAudio.WriteWave(output, input, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, input.ReadCalls);
        Assert.Equal(0, output.BytesWritten);
        Assert.False(input.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteWave_CancellationPartwayThroughPayloadReadStopsBeforePcmWrite(bool throwIo)
    {
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        using var input = new WiiDspObservedInput(WiiDspStreamingFixture.BuildRepeated(10000), 8,
            () =>
            {
                // Twelve short reads complete the96-byte header, read20 is
                // inside the first encoded block, not header validation or EOF.
                if (++reads != 20)
                {
                    return;
                }

                cancellation.Cancel();
                if (throwIo)
                {
                    throw new IOException("payload read canceled while device failed");
                }
            });
        using var output = new WiiDspObservedOutput();

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WiiDspAudio.WriteWave(output, input, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(20, input.ReadCalls);
        Assert.Equal(160, input.BytesRead);
        Assert.Equal(44, output.BytesWritten);
        Assert.Equal(0, output.PcmWrites);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(200000, false)]
    [InlineData(200000, true)]
    public void WriteWave_CancellationDuringFirstOrFinalPcmWritePropagates(int sampleCount, bool throwIo)
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new WiiDspObservedInput(WiiDspStreamingFixture.BuildRepeated(sampleCount));
        using var output = new WiiDspObservedOutput(afterPcmWrite: () =>
        {
            cancellation.Cancel();
            if (throwIo)
            {
                throw new IOException("write canceled while device failed");
            }
        });

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WiiDspAudio.WriteWave(output, input, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, output.PcmWrites);
        Assert.False(input.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    [Fact]
    public void WriteWave_VirtualInputHasBoundedAllocationReadsAndWrites()
    {
        // Warm the same managed path before measuring. This is a bounded synthetic
        // 4M-sample operation, not a duration-sized allocation or corpus sweep.
        using (var warmInput = new WiiDspObservedInput(WiiDspStreamingFixture.BuildRepeated(14)))
        using (var warmOutput = new WiiDspObservedOutput())
        {
            WiiDspAudio.WriteWave(warmOutput, warmInput, TestContext.Current.CancellationToken);
        }

        const int sampleCount = 4_000_003;
        using var input = new WiiDspVirtualInput(sampleCount, 7777);
        using var output = new WiiDspObservedOutput(assertUnitPcm: true);
        var allocationStart = GC.GetAllocatedBytesForCurrentThread();

        var probe = WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken);

        var allocation = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        outputLog.WriteLine($"DSP virtual streaming: samples={sampleCount}, allocatedBytes={allocation}, " +
                            $"encodedBytes={input.BytesRead}, wavBytes={output.BytesWritten}, " +
                            $"maximumReadRequest={input.MaximumRequestedRead}, maximumWrite={output.MaximumWrite}");
        Assert.Equal(sampleCount, probe.SampleCount);
        Assert.Equal(44L + sampleCount * 2L, output.BytesWritten);
        Assert.Equal(input.EncodedLength, input.BytesRead);
        Assert.True(input.EndOfStreamReads > 0);
        Assert.InRange(allocation, 0, 2_000_000);
        Assert.InRange(input.MaximumRequestedRead, 1, 128 * 1024);
        Assert.InRange(output.MaximumWrite, 1, 128 * 1024);
        Assert.True(output.PcmWrites > 1);
    }

    [Fact]
    public void WriteWave_RiffOverflowFailsBeforeReadingPayloadOrWritingOutput()
    {
        var sampleCount = checked((int)((uint.MaxValue - 36L) / 2 + 1));
        using var input = new WiiDspVirtualInput(sampleCount, forbidPayloadReads: true);
        using var output = new WiiDspObservedOutput();
        var allocationStart = GC.GetAllocatedBytesForCurrentThread();

        var error = Record.Exception(() => WiiDspAudio.WriteWave(output, input, TestContext.Current.CancellationToken));
        var allocation = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        outputLog.WriteLine($"DSP RIFF overflow: samples={sampleCount}, allocatedBytes={allocation}, " +
                            $"inputBytesRead={input.BytesRead}, outputBytesWritten={output.BytesWritten}");

        Assert.NotNull(error);
        Assert.True(error is InvalidDataException or ArgumentOutOfRangeException, error.ToString());
        Assert.Contains("RIFF", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(allocation, 0, 1_000_000);
        Assert.Equal(WiiDspAudio.HeaderSize, input.BytesRead);
        Assert.Equal(0, output.BytesWritten);
    }

    internal static void AssertMalformed(Exception? error)
    {
        Assert.NotNull(error);
        Assert.True(error is InvalidDataException or EndOfStreamException, error.ToString());
    }
}

internal static class WiiDspStreamingFixture
{
    internal static byte[] Header(int sampleCount, int sampleRate = 32000)
    {
        var bytes = new byte[WiiDspAudio.HeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)sampleCount);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), checked((uint)(((long)sampleCount + 13) / 14 * 16)));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), (uint)sampleRate);
        return bytes;
    }

    internal static byte[] BuildRepeated(int sampleCount)
    {
        var data = new byte[checked(WiiDspAudio.HeaderSize + (sampleCount + 13) / 14 * 8)];
        Header(sampleCount).CopyTo(data, 0);
        for (var offset = WiiDspAudio.HeaderSize; offset < data.Length; offset += 8)
        {
            data.AsSpan(offset + 1, 7).Fill(0x11);
        }

        return data;
    }

    internal static byte[] BuildTransitions(out short[] expectedPcm)
    {
        var data = BuildRepeated(31);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x0C), 1);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x40), 10);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x42), 20);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x3E), 0x10);
        // Predictor 1: h2 + nibble, predictor 2: h1 + nibble*2,
        // predictor 3: h2 + nibble. These closed-form runs are the oracle,
        // independently pinned below, not a second copy of the decoder loop.
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x22), 2048);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x24), 2048);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x2A), 2048);
        data[0x60] = 0x10;
        data[0x68] = 0x21;
        data.AsSpan(0x69, 7).Fill(0xFF);
        data[0x70] = 0x30;
        data[0x72] = 0x17;
        data.AsSpan(0x73, 5).Fill(0x77); // Nonzero padding must not become PCM.
        expectedPcm =
        [
            21, 11, 22, 12, 23, 13, 24, 14, 25, 15, 26, 16, 27, 17,
            15, 13, 11, 9, 7, 5, 3, 1, -1, -3, -5, -7, -9, -11, -8, -10, -7
        ];
        return data;
    }

    internal static byte[] ExpectedWave(ReadOnlySpan<short> pcm, int sampleRate = 32000)
    {
        var wave = new byte[44 + pcm.Length * 2];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), (uint)(wave.Length - 8));
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), (uint)sampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(40), (uint)pcm.Length * 2);
        for (var index = 0; index < pcm.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44 + index * 2), pcm[index]);
        }

        return wave;
    }
}

internal sealed class WiiDspObservedInput(byte[] bytes, int maximumRead = int.MaxValue, Action? afterRead = null)
    : Stream
{
    public int ReadCalls { get; private set; }
    public int BytesRead { get; private set; }
    public int EndOfStreamReads { get; private set; }
    public bool IsDisposed { get; private set; }
    public override bool CanRead => !IsDisposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ReadCalls++;
        var count = Math.Min(buffer.Length, Math.Min(maximumRead, bytes.Length - BytesRead));
        bytes.AsSpan(BytesRead, count).CopyTo(buffer);
        BytesRead += count;
        if (count == 0 && buffer.Length > 0)
        {
            EndOfStreamReads++;
        }

        afterRead?.Invoke();
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}

internal sealed class WiiDspVirtualInput(
    int sampleCount,
    int maximumRead = int.MaxValue,
    bool forbidPayloadReads = false) : Stream
{
    private readonly byte[] _header = WiiDspStreamingFixture.Header(sampleCount);
    public long EncodedLength { get; } = WiiDspAudio.HeaderSize + ((long)sampleCount + 13) / 14 * 8;
    public long BytesRead { get; private set; }
    public int MaximumRequestedRead { get; private set; }
    public int EndOfStreamReads { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        MaximumRequestedRead = Math.Max(MaximumRequestedRead, buffer.Length);
        var remaining = BytesRead < _header.Length ? _header.Length - BytesRead : EncodedLength - BytesRead;
        var count = (int)Math.Min(buffer.Length, Math.Min(maximumRead, remaining));
        if (count == 0)
        {
            if (buffer.Length > 0)
            {
                EndOfStreamReads++;
            }

            return 0;
        }

        if (BytesRead < _header.Length)
        {
            _header.AsSpan((int)BytesRead, count).CopyTo(buffer);
        }
        else
        {
            if (forbidPayloadReads)
            {
                throw new InvalidOperationException("RIFF overflow must precede payload reads");
            }

            buffer[..count].Fill(0x11);
            var firstHeader = (int)((8 - (BytesRead - _header.Length) % 8) % 8);
            for (var index = firstHeader; index < count; index += 8)
            {
                buffer[index] = 0;
            }
        }

        BytesRead += count;
        return count;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}

internal sealed class WiiDspObservedOutput(
    Stream? forward = null,
    Action? afterPcmWrite = null,
    bool assertUnitPcm = false) : Stream
{
    public long BytesWritten { get; private set; }
    public int MaximumWrite { get; private set; }
    public int PcmWrites { get; private set; }
    public bool IsDisposed { get; private set; }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !IsDisposed;
    public override long Length => BytesWritten;

    public override long Position
    {
        get => BytesWritten;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        MaximumWrite = Math.Max(MaximumWrite, buffer.Length);
        var pcmOffset = (int)Math.Clamp(44 - BytesWritten, 0, buffer.Length);
        var pcm = buffer[pcmOffset..];
        if (assertUnitPcm)
        {
            // The virtual input is predictor0/scale1 with nibble1 everywhere.
            // Validate every output byte without allocating a PCM-sized oracle.
            for (var index = 0; index < pcm.Length; index++)
            {
                var logicalOffset = BytesWritten + pcmOffset + index - 44;
                var expected = (logicalOffset & 1) == 0 ? (byte)1 : (byte)0;
                if (pcm[index] != expected)
                {
                    throw new InvalidDataException($"Unexpected synthetic PCM byte at {logicalOffset}");
                }
            }
        }

        forward?.Write(buffer);
        BytesWritten += buffer.Length;
        if (pcm.Length > 0)
        {
            PcmWrites++;
            afterPcmWrite?.Invoke();
        }
    }

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }

    public override void Flush()
    {
        forward?.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }
}