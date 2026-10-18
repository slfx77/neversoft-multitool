// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the proposed bounded stream detector against retained decisions, literal envelopes and read boundaries.</summary>
/// <param name="output">Records the warmed calling-thread allocation after the measured interval.</param>
public sealed class SpuStereoMusicDetectionStreamingTests(ITestOutputHelper output)
{
    /// <summary>The unchanged span detector remains the decision oracle for complete fixed inputs, including predictor/fallback bytes.</summary>
    /// <param name="pairs">The admitted complete physical L/R pair count.</param>
    /// <param name="mixedHeaders">Whether independent block headers exercise predictor continuity and invalid-header fallbacks.</param>
    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(24, false)]
    public void StreamDecisionMatchesRetainedSpan(int pairs, bool mixedHeaders)
    {
        var bytes = new byte[pairs * 2 * VagConversionTestStream.StereoChunkBytes];
        using (var original = new VagConversionTestStream("stereo", bytes.Length))
        {
            original.ReadExactly(bytes);
        }
        if (mixedHeaders)
        {
            // Two history-bearing blocks cross the 64-KiB physical read boundary.
            bytes[65520] = 0x1C;
            bytes.AsSpan(65522, 14).Fill(0x22);
            bytes[65536] = 0x1C;
            bytes.AsSpan(65538, 14).Fill(0x22);
            bytes[98304] = 0xFC; // Invalid filter uses the retained filter-zero fallback.
            bytes[98320] = 0x0F; // Invalid shift uses the retained shift-nine fallback.
        }
        var expected = SpuStereoMusicStream.IsStereoMusic(bytes);
        using var cursor = new MemoryStream(bytes, writable: false) { Position = 17 };

        var actual = SpuStereoMusicStream.IsStereoMusic(cursor, TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        if (!mixedHeaders)
        {
            Assert.True(expected);
        }
        Assert.Equal(bytes.Length, cursor.Position);
        Assert.True(cursor.CanRead);
    }

    /// <summary>Both early ends still require all twenty-four pairs, ignoring the twenty-fifth pair and partial tail.</summary>
    [Fact]
    public void EarlyEndsRetainCompletePrefixReadAndPairBudget()
    {
        const long prefixBytes = 24L * 2 * VagConversionTestStream.StereoChunkBytes;
        using var cursor = new VagConversionTestStream("stereo",
            25L * 2 * VagConversionTestStream.StereoChunkBytes + 15, maximumReadBytes: 4096)
        {
            EndLeft = 0,
            EndRight = 0,
            Position = 17,
            ReadableLimit = prefixBytes
        };

        var result = SpuStereoMusicStream.IsStereoMusic(cursor, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(prefixBytes, cursor.BytesRead);
        Assert.Equal(prefixBytes, cursor.Position);
        Assert.Equal(65536, cursor.MaximumRequestedBytes);
        Assert.False(cursor.Closed);
    }

    /// <summary>A source below two complete pairs remains unread and retains its original coordinate.</summary>
    [Fact]
    public void TooShortInputDoesNotResetOrReadCursor()
    {
        using var cursor = new VagConversionTestStream("stereo", 3L * VagConversionTestStream.StereoChunkBytes)
        {
            Position = 17
        };

        Assert.False(SpuStereoMusicStream.IsStereoMusic(cursor, TestContext.Current.CancellationToken));

        Assert.Equal(0, cursor.BytesRead);
        Assert.Equal(17, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>Source faults keep their identity after early channel ends; cancellation retains the existing full-read boundary.</summary>
    /// <param name="cancel">Cancels during the first short read instead of throwing a later original source failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadBoundariesPreserveOriginalErrorAndCancellation(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var original = new IOException("Original detector read failure.");
        var reads = 0;
        using var cursor = new VagConversionTestStream("stereo",
            4L * VagConversionTestStream.StereoChunkBytes, maximumReadBytes: 4096)
        {
            EndLeft = 0,
            EndRight = 0,
            AfterRead = () =>
            {
                reads++;
                if (cancel && reads == 1)
                {
                    cancellation.Cancel();
                }
                if (!cancel && reads == 64)
                {
                    throw original;
                }
            }
        };

        var error = Record.Exception(() => SpuStereoMusicStream.IsStereoMusic(cursor, cancellation.Token));

        if (cancel)
        {
            var canceled = Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Equal(cancellation.Token, canceled.CancellationToken);
            Assert.Equal(65536, cursor.BytesRead);
            Assert.Equal(16, reads);
        }
        else
        {
            Assert.Same(original, error);
            Assert.Equal(262144, cursor.BytesRead);
            Assert.Equal(64, reads);
        }
        Assert.Equal(cursor.BytesRead, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>Thirty-seven blocks complete one literal envelope, include the end block, and discard its partial final window.</summary>
    /// <param name="header">Filter-zero SPU shift selecting unit samples or signed minimum samples.</param>
    /// <param name="packed">Independent repeated nibbles.</param>
    /// <param name="expected">The literal mean absolute amplitude of the first 1,024 samples.</param>
    [Theory]
    [InlineData(0x0C, 0x21, 1.5)]
    [InlineData(0x00, 0x88, 32768.0)]
    public void ChannelEnvelopeKeepsLiteralMeanAndFirstEnd(int header, int packed, double expected)
    {
        var channel = new SpuStereoDetectionChannel();
        Span<byte> block = stackalloc byte[16];
        block[0] = (byte)header;
        block[1] = 0;
        block[2..].Fill((byte)packed);
        Span<short> scratch = stackalloc short[28];
        Span<double> envelope = stackalloc double[2];
        envelope.Fill(97);
        for (var index = 0; index < 37; index++)
        {
            block[1] = index == 36 ? (byte)1 : (byte)0;
            channel.Append(block, scratch, envelope, 1024);
        }

        Assert.Equal(1, channel.CompletedWindows);
        Assert.Equal(expected, envelope[0]);
        Assert.Equal(97d, envelope[1]);
        block.Fill(0xFF);
        channel.Append(block, scratch, envelope, 1024);
        Assert.Equal(1, channel.CompletedWindows);
        Assert.Equal(expected, envelope[0]);
        Assert.Equal(97d, envelope[1]);
    }

    /// <summary>The original minimum is eight complete envelope windows, not eight rounded or zero-padded entries.</summary>
    /// <param name="endBlock">The included end block in both independent channel timelines.</param>
    /// <param name="expected">The original decision for seven or eight perfectly correlated variable windows.</param>
    [Theory]
    [InlineData(291, false)]
    [InlineData(292, true)]
    public void CompleteEnvelopeCountRetainsSevenVersusEightGate(int endBlock, bool expected)
    {
        using var cursor = new VagConversionTestStream("stereo", 4L * VagConversionTestStream.StereoChunkBytes)
        {
            EndLeft = endBlock,
            EndRight = endBlock
        };

        Assert.Equal(expected, SpuStereoMusicStream.IsStereoMusic(cursor, TestContext.Current.CancellationToken));
        Assert.Equal(cursor.Length, cursor.Position);
        Assert.Equal(cursor.Length, cursor.BytesRead);
    }

    /// <summary>The warmed stream-only detector avoids its previous complete-prefix, deinterleaved and PCM arrays.</summary>
    /// <remarks>The caller's virtual source has no encoded backing array. Warmup and assertions stay outside the
    /// measured interval. The authored 256 KiB ceiling is unmeasured until the candidate is compiled and run; it
    /// measures calling-thread managed allocation, not native allocation or peak process memory.</remarks>
    [Fact]
    public void StreamDetectorAllocationRemainsBelowEncodedPrefix()
    {
        const int prefixBytes = 24 * 2 * VagConversionTestStream.StereoChunkBytes;
        using (var warm = new VagConversionTestStream("stereo", prefixBytes))
        {
            Assert.True(SpuStereoMusicStream.IsStereoMusic(warm, TestContext.Current.CancellationToken));
        }
        using var cursor = new VagConversionTestStream("stereo", prefixBytes);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = SpuStereoMusicStream.IsStereoMusic(cursor, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"Warmed stream detector allocated {allocated:N0} managed calling-thread bytes " +
                         $"while reading its {prefixBytes:N0}-byte prefix.");
        Assert.True(result);
        Assert.InRange(allocated, 0, 256 * 1024);
        Assert.Equal(prefixBytes, cursor.BytesRead);
        Assert.Equal(prefixBytes, cursor.Position);
        Assert.False(cursor.Closed);
    }
}
