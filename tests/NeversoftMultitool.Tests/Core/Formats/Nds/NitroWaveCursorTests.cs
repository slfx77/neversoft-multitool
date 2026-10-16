using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Checks exact Nitro sample math and the real channel cursor's bounded state across arbitrary windows.</summary>
public sealed class NitroWaveCursorTests
{
    /// <summary>Independent hand-calculated samples pin separate truncation, low-nibble order and odd-window retention.</summary>
    [Fact]
    public void OddSampleWindowsPreserveEveryGoldenAdpcmNibble()
    {
        byte[] block = [0, 0, 0, 0, 0x07, 0x81, 0xF2, 0x00];
        short[] expected = [11, 13, 17, 16, 23, 4, 6, 8];
        using var input = new NdsStreamingTestInput(block, block.Length, maximumRead: 1);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, block.Length);
        var actual = new short[expected.Length];
        var at = 0;
        foreach (var length in new[] { 1, 3, 1, 3 })
        {
            at += cursor.Read(actual.AsSpan(at, length), TestContext.Current.CancellationToken);
        }

        Assert.Equal(expected.Length, at);
        Assert.Equal(expected, actual);
        Assert.Equal(expected, SwavFile.DecodeWave(NitroWaveType.Adpcm, block));
        Assert.Equal(0, cursor.Read(actual, TestContext.Current.CancellationToken));
        var clipped = new short[3];
        Assert.Equal(3, NitroAdpcm.Decode(block, clipped));
        Assert.Equal(expected[..3], clipped);
        Assert.Equal(block.Length, input.BytesRead);
        Assert.True(input.CanRead);
    }

    /// <summary>The original seven-bit index clamp and asymmetric signed saturation remain exact.</summary>
    [Fact]
    public void GoldenAdpcmClampsHeaderIndexAndBothPredictorLimits()
    {
        byte[] block = [0xFF, 0x7F, 0xFF, 0xFF, 0x77, 0xFF];
        short[] expected = [32767, 32767, -28669, -32767];
        using var input = new MemoryStream(block, writable: false);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, block.Length);
        var samples = new short[4];

        Assert.Equal(4, cursor.Read(samples, TestContext.Current.CancellationToken));

        Assert.Equal(expected, samples);
        Assert.Equal(expected, SwavFile.DecodeWave(NitroWaveType.Adpcm, block));
        Assert.Equal(new short[] { -32767, -32767 },
            SwavFile.DecodeWave(NitroWaveType.Adpcm, new byte[] { 0, 0x80, 0, 0, 0x88 }));
    }

    /// <summary>ADPCM's predictor header is never emitted, including incomplete headers.</summary>
    /// <param name="length">Available bytes from an empty block through a header-only block.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AdpcmHeaderAtMostFourBytesProducesNoSamplesOrReads(int length)
    {
        using var input = new NdsStreamingTestInput(new byte[length], length);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, length);
        short[] samples = [1234];

        Assert.Equal(0, cursor.Read(samples, TestContext.Current.CancellationToken));

        Assert.Equal(1234, samples[0]);
        Assert.Equal(0, input.BytesRead);
        Assert.Empty(SwavFile.DecodeWave(NitroWaveType.Adpcm, new byte[length]));
    }

    /// <summary>Predictor and step state continue across several encoded refills while legacy clipping remains unchanged.</summary>
    [Fact]
    public void AdpcmStateContinuesAcrossFixedEncodedWindows()
    {
        var block = Block(4096 * 3 + 17, 0x3197, 31);
        var expected = SwavFile.DecodeWave(NitroWaveType.Adpcm, block);
        using var input = new NdsStreamingTestInput(block, block.Length, maximumRead: 7);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, block.Length);
        var actual = new short[expected.Length];
        var at = 0;
        while (at < actual.Length)
        {
            var count = cursor.Read(actual.AsSpan(at, Math.Min(8191, actual.Length - at)), TestContext.Current.CancellationToken);
            Assert.InRange(count, 1, actual.Length - at);
            at += count;
        }

        Assert.Equal(expected, actual);
        Assert.Equal(0, cursor.Read(actual, TestContext.Current.CancellationToken));
        Assert.InRange(input.MaximumRequestedBytes, 1, 4096);
        Assert.Equal(block.Length, input.BytesRead);
    }

    /// <summary>Reset discards unused samples and seeds a new block, even when the previous request ended on a low nibble.</summary>
    [Fact]
    public void ResetDiscardsCachedSamplesAndOriginalBlockState()
    {
        byte[] first = [0, 0, 0, 0, 0x07, 0x81, 0xF2, 0];
        byte[] second = [0xE8, 0x03, 0, 0, 0x07];
        using var input = new MemoryStream([.. first, .. second], writable: false);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, first.Length);
        var one = new short[1];
        Assert.Equal(1, cursor.Read(one, TestContext.Current.CancellationToken));
        Assert.Equal(11, one[0]);
        cursor.Reset(first.Length, second.Length);
        short[] next = [0, 0, 1234];

        Assert.Equal(2, cursor.Read(next, TestContext.Current.CancellationToken));

        Assert.Equal(new short[] { 1011, 1013, 1234 }, next);
        cursor.Reset(0, first.Length);
        Assert.Equal(1, cursor.Read(one, TestContext.Current.CancellationToken));
        Assert.Equal(11, one[0]);
    }

    /// <summary>Two real cursors refill their own channel offsets after the other cursor has moved the shared stream.</summary>
    [Fact]
    public void AlternatingChannelCursorsSeekTheirOwnEncodedOffsets()
    {
        var left = Block(4096 + 19, -1000, 13);
        var right = Block(4096 + 19, 2000, 27);
        using var input = new NdsStreamingTestInput([.. left, .. right], left.Length + right.Length, maximumRead: 5);
        var leftCursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        var rightCursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        leftCursor.Reset(0, left.Length);
        rightCursor.Reset(left.Length, right.Length);
        var expectedLeft = SwavFile.DecodeWave(NitroWaveType.Adpcm, left);
        var expectedRight = SwavFile.DecodeWave(NitroWaveType.Adpcm, right);
        var actualLeft = new short[expectedLeft.Length];
        var actualRight = new short[expectedRight.Length];
        var at = 0;
        while (at < actualLeft.Length)
        {
            var count = Math.Min(17, actualLeft.Length - at);
            Assert.Equal(count, leftCursor.Read(actualLeft.AsSpan(at, count), TestContext.Current.CancellationToken));
            Assert.Equal(count, rightCursor.Read(actualRight.AsSpan(at, count), TestContext.Current.CancellationToken));
            at += count;
        }

        Assert.Equal(expectedLeft, actualLeft);
        Assert.Equal(expectedRight, actualRight);
        Assert.Equal(left.Length + right.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 4096);
    }

    /// <summary>The shared PCM kernel preserves signed conversion and ignores only PCM16's incomplete final word.</summary>
    /// <param name="waveType">The original signed PCM encoding.</param>
    [Theory]
    [InlineData(NitroWaveType.Pcm8)]
    [InlineData(NitroWaveType.Pcm16)]
    public void PcmGoldenSamplesSurviveOddShortSourceAndDestinationWindows(NitroWaveType waveType)
    {
        byte[] payload = [0x80, 0xFF, 0x00, 0x7F, 0x01];
        short[] expected = waveType == NitroWaveType.Pcm8 ? [-32768, -256, 0, 32512, 256] : [-128, 32512];
        using var input = new NdsStreamingTestInput(payload, payload.Length, maximumRead: 1);
        var cursor = new NitroWaveCursor(input, waveType);
        cursor.Reset(0, payload.Length);
        var actual = new short[expected.Length];
        for (var sample = 0; sample < actual.Length; sample++)
        {
            Assert.Equal(1, cursor.Read(actual.AsSpan(sample, 1), TestContext.Current.CancellationToken));
        }

        Assert.Equal(expected, actual);
        Assert.Equal(expected, SwavFile.DecodeWave(waveType, payload));
        Assert.Equal(0, cursor.Read(actual, TestContext.Current.CancellationToken));
        Assert.Equal(waveType == NitroWaveType.Pcm8 ? 5 : 4, input.BytesRead);
    }

    /// <summary>A multi-gigabyte source span retains only fixed caches and never requests an encoded read over 4096 bytes.</summary>
    [Fact]
    public void LargeVirtualSourceSpanUsesFixedAllocationAndBoundedReads()
    {
        const long start = 3L * 1024 * 1024 * 1024;
        using var input = new NdsStreamingTestInput([], start + int.MaxValue, maximumRead: 997);
        var samples = new short[8193];
        var token = TestContext.Current.CancellationToken;
        var warmup = new NitroWaveCursor(input, NitroWaveType.Pcm16);
        warmup.Reset(0, 2);
        Assert.Equal(1, warmup.Read(samples.AsSpan(0, 1), token));
        var before = GC.GetAllocatedBytesForCurrentThread();

        var cursor = new NitroWaveCursor(input, NitroWaveType.Pcm16);
        cursor.Reset(start, int.MaxValue);
        var written = 0;
        for (var window = 0; window < 128; window++)
        {
            written += cursor.Read(samples, token);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(128 * samples.Length, written);
        Assert.InRange(allocated, 0, 32 * 1024);
        Assert.All(samples, sample => Assert.Equal(0x5A5A, sample));
        Assert.InRange(input.MaximumRequestedBytes, 1, 4096);
        Assert.InRange(input.BytesRead, written * 2L + 2, written * 2L + 4096 + 2);
        Assert.InRange(input.FurthestRead, start, start + written * 2L + 4096);
        Assert.True(input.CanRead);
    }

    /// <summary>Cancellation between short reads stops the current bounded fill without publishing partial samples.</summary>
    [Fact]
    public void CancellationBetweenPartialReadsStopsBeforeAnySamplesAreCopied()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new NdsStreamingTestInput([0, 0, 0, 0, 0x07], 5, maximumRead: 1)
        {
            AfterRead = cancellation.Cancel
        };
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, 5);
        short[] samples = [1234];

        var failure = Assert.Throws<OperationCanceledException>(() => cursor.Read(samples, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, input.BytesRead);
        Assert.Equal(1234, samples[0]);
        Assert.True(input.CanRead);
    }

    /// <summary>A canceled cache read consumes no high nibble, and the caller can continue with a valid token.</summary>
    [Fact]
    public void CancellationDoesNotConsumeAlreadyDecodedSamples()
    {
        using var input = new MemoryStream(new byte[] { 0, 0, 0, 0, 0x07 }, writable: false);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        cursor.Reset(0, 5);
        var sample = new short[1];
        Assert.Equal(1, cursor.Read(sample, TestContext.Current.CancellationToken));
        Assert.Equal(11, sample[0]);

        Assert.Throws<OperationCanceledException>(() => cursor.Read(sample, new CancellationToken(true)));

        Assert.Equal(11, sample[0]);
        Assert.Equal(1, cursor.Read(sample, TestContext.Current.CancellationToken));
        Assert.Equal(13, sample[0]);
    }

    /// <summary>Reset validates complete source spans, and real premature EOF remains a source failure without ownership transfer.</summary>
    [Fact]
    public void InvalidSourceSpansAndPrematureEofRemainObservable()
    {
        using var input = new NdsStreamingTestInput([0, 0, 0, 0, 0x07], 8, readableLength: 5);
        var cursor = new NitroWaveCursor(input, NitroWaveType.Adpcm);
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Reset(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Reset(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Reset(9, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Reset(7, 2));
        cursor.Reset(0, 8);

        Assert.Throws<EndOfStreamException>(() => cursor.Read(new short[8], TestContext.Current.CancellationToken));

        Assert.True(input.CanRead);
        Assert.Equal(5, input.BytesRead);
    }

    /// <summary>Creates a small deterministic encoded block; expected continuation comes from the preserved legacy API.</summary>
    private static byte[] Block(int length, short predictor, byte index)
    {
        var block = new byte[length];
        BinaryPrimitives.WriteInt16LittleEndian(block, predictor);
        block[2] = index;
        for (var at = 4; at < block.Length; at++)
        {
            block[at] = unchecked((byte)(at * 37 + index));
        }
        return block;
    }
}
