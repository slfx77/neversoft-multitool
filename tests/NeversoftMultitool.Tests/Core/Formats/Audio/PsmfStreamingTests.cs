// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded ATRAC framing, unchanged OMA bytes, and validation priority on actual borrowed PSMF cursors.</summary>
/// <param name="paths">Locates the optional unchanged private PSP fixture.</param>
public sealed class PsmfStreamingTests(TestPaths paths)
{
    /// <summary>The real PSP soundtrack remains byte-identical to the frozen OMA emitted before the bounded parser rewrite.</summary>
    [Fact]
    public void RealShabaSoundtrackMatchesFrozenPreRewriteOmaHash()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
                "PSP_GAME", "USRDIR", "Movies", "shaba.pmf")
            : string.Empty;
        Assert.SkipWhen(!File.Exists(path), "Original THUG2 Remix PSP final shaba.pmf fixture not found.");
        using var input = File.OpenRead(path);
        Assert.Equal(352256, input.Length);
        Assert.Equal("a1eddbb35db73b364d6d02d5201bebab83243253590e9a06d2afdb049c278f68",
            Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant());
        using var directory = new AudioConversionTestDirectory();
        var outputPath = Path.Combine(directory.Path, "shaba.oma");

        Assert.True(PsmfAudioExtractor.TryWriteOma(input, outputPath, out var probe, out var error,
            TestContext.Current.CancellationToken), error);

        Assert.Equal(new PsmfAudioProbeResult(true, 0, 42, 146, 568, 44100, 2, 146 * 2048d / 44100), probe);
        using var output = File.OpenRead(outputPath);
        Assert.Equal(81856, output.Length);
        Assert.Equal("25e5c011f972eb8f483331b7bf23449a7b363222992446982e968b4de1f153cf",
            Convert.ToHexString(SHA256.HashData(output)).ToLowerInvariant());
        Assert.True(input.CanRead);
    }

    /// <summary>Independent fragments may split the sync, parameter word, frame header, and body without changing any admitted byte.</summary>
    /// <param name="fragmentSize">The deliberately unrelated append boundary.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(113)]
    public void AccumulatorAcceptsIndependentlyFragmentedHeadersAndBodies(int fragmentSize)
    {
        var first = Frame(568, 0);
        var second = Frame(568, 1);
        var elementary = first.Concat(second).ToArray();
        using var output = new MemoryStream();
        var accumulator = new PsmfAudioFrameAccumulator(output);
        for (var offset = 0; offset < elementary.Length; offset += fragmentSize)
        {
            accumulator.Append(elementary.AsSpan(offset, Math.Min(fragmentSize, elementary.Length - offset)),
                TestContext.Current.CancellationToken);
        }

        Assert.True(accumulator.IsAtracCandidate);
        Assert.True(accumulator.TryComplete(0xA3, 19, out var audio, out var error), error);
        Assert.Equal((byte)0xA3, audio.Metadata.PrivateStreamId);
        Assert.Equal(19, audio.Metadata.PacketCount);
        Assert.Equal(2, audio.Metadata.FrameCount);
        Assert.Equal(568, audio.Metadata.FrameSize);
        Assert.Equal(44100, audio.Metadata.SampleRate);
        Assert.Equal(2, audio.Metadata.Channels);
        Assert.Equal(4096 / 44100d, audio.Metadata.DurationSeconds);
        Assert.Equal((ushort)0x2845, audio.CodecParameters);
        Assert.Equal(first.AsSpan(8).ToArray().Concat(second.AsSpan(8).ToArray()), output.ToArray());
        Assert.True(output.CanWrite);
    }

    /// <summary>Incomplete current frames precede their own sync or parameter errors, while an earlier complete bad frame remains primary.</summary>
    /// <param name="variant">An independently authored malformed frame boundary.</param>
    /// <param name="expected">The established diagnostic category.</param>
    [Theory]
    [InlineData("bad-sync-full", "sync is missing at frame 1")]
    [InlineData("changed-parameters-full", "codec parameters change at frame 1")]
    [InlineData("bad-sync-partial", "partial frame")]
    [InlineData("changed-parameters-partial", "partial frame")]
    [InlineData("earlier-bad-sync", "sync is missing at frame 1")]
    [InlineData("unsupported-layout-partial", "unsupported channel layout or sample rate")]
    [InlineData("unsupported-rate-partial", "unsupported channel layout or sample rate")]
    public void AccumulatorPreservesExistingErrorPriority(string variant, string expected)
    {
        var first = Frame(568, 0);
        var second = Frame(568, 1);
        byte[] elementary;
        if (variant.StartsWith("unsupported-", StringComparison.Ordinal))
        {
            var parameters = variant == "unsupported-layout-partial" ? (ushort)0x2045 : (ushort)0xA845;
            BinaryPrimitives.WriteUInt16BigEndian(first.AsSpan(2), parameters);
            elementary = first.AsSpan(0, 9).ToArray();
        }
        else
        {
            if (variant.Contains("sync", StringComparison.Ordinal))
            {
                second[0] = 0;
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(second.AsSpan(2), 0x2445);
            }
            elementary = variant.EndsWith("partial", StringComparison.Ordinal)
                ? first.Concat(second.AsSpan(0, 19).ToArray()).ToArray()
                : first.Concat(second).ToArray();
            if (variant == "earlier-bad-sync")
            {
                elementary = elementary.Concat(first.AsSpan(0, 19).ToArray()).ToArray();
            }
        }
        var accumulator = new PsmfAudioFrameAccumulator();
        accumulator.Append(elementary, TestContext.Current.CancellationToken);

        Assert.True(accumulator.IsAtracCandidate);
        Assert.False(accumulator.TryComplete(0, 2, out _, out var error));
        Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A million small complete frames retain a positive exact duration beyond the former signed-int sample multiplication limit.</summary>
    [Fact]
    public void DurationDoesNotOverflowAfter1048576Frames()
    {
        const int frameCount = 1_048_577;
        var frame = Frame(24, 0);
        var accumulator = new PsmfAudioFrameAccumulator();
        var token = TestContext.Current.CancellationToken;
        for (var index = 0; index < frameCount; index++)
        {
            accumulator.Append(frame, token);
        }

        Assert.True(accumulator.TryComplete(0, 1, out var audio, out var error), error);
        Assert.Equal(frameCount, audio.Metadata.FrameCount);
        Assert.Equal(frameCount * 2048d / 44100, audio.Metadata.DurationSeconds);
        Assert.True(audio.Metadata.DurationSeconds > 0);
    }

    /// <summary>OMA publication preserves the independent literal header and every original compressed body, without owning the source cursor.</summary>
    /// <param name="frameSize">One existing original ATRAC frame extent.</param>
    [Theory]
    [InlineData(568)]
    [InlineData(752)]
    public void BorrowedStreamWritesOriginalOmaByteOracle(int frameSize)
    {
        var bytes = PsmfTestBuilder.Create(2, frameSize, splitPayload: true);
        using var input = new PsmfGeneratedInput([], 0, bytes.AsSpan(0x800).ToArray(), maximumRead: 3);
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "original.oma");

        Assert.True(PsmfAudioExtractor.TryWriteOma(input, path, out var probe, out var error,
            TestContext.Current.CancellationToken), error);

        var expected = new byte[96 + 2 * (frameSize - 8)];
        "EA3\0"u8.CopyTo(expected);
        expected[5] = 96;
        expected[6] = byte.MaxValue;
        expected[7] = byte.MaxValue;
        expected[32] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(expected.AsSpan(34), checked((ushort)(0x2800 | (frameSize - 16) / 8)));
        Frame(frameSize, 0).AsSpan(8).CopyTo(expected.AsSpan(96));
        Frame(frameSize, 1).AsSpan(8).CopyTo(expected.AsSpan(96 + frameSize - 8));
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Equal(2, probe.FrameCount);
        Assert.Equal(2, probe.PacketCount);
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
        Assert.True(input.Rewinds >= 1);
    }

    /// <summary>Two ATRAC prefixes remain ambiguous even when one candidate's later frame validation would fail.</summary>
    /// <param name="firstMalformed">Whether the first prefix declares an unsupported initial layout.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultipleCandidateChannelsOutrankIndividualFrameErrors(bool firstMalformed)
    {
        var first = Frame(568, 0);
        if (firstMalformed)
        {
            BinaryPrimitives.WriteUInt16BigEndian(first.AsSpan(2), 0x2045);
        }
        var packets = Private(0, first).Concat(Private(1, Frame(568, 1))).ToArray();
        using var input = new PsmfGeneratedInput([], 0, packets);
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prior.oma");
        byte[] sentinel = [9, 8, 7];
        File.WriteAllBytes(path, sentinel);

        Assert.False(PsmfAudioExtractor.TryWriteOma(input, path, out _, out var error,
            TestContext.Current.CancellationToken));

        Assert.Contains("2 ATRAC3+ streams", error, StringComparison.Ordinal);
        Assert.Contains("multiple-track", error, StringComparison.Ordinal);
        Assert.Equal(sentinel, File.ReadAllBytes(path));
        Assert.False(input.Closed);
    }

    /// <summary>Large video bodies are skipped by their declared extents even when the logical PSMF exceeds a managed array limit.</summary>
    [Fact]
    public void ProbeSkipsGeneratedVideoBodiesAboveTwoGiB()
    {
        var tail = PsmfTestBuilder.Create(2, 568, splitPayload: true).AsSpan(0x800).ToArray();
        using var input = new PsmfGeneratedInput([0, 0, 1, 0xE0, 0xFF, 0xFF], 32768, tail,
            maximumRead: 3, packetExtent: 6 + ushort.MaxValue, rejectGeneratedBody: true);
        Assert.True(input.Length > int.MaxValue);

        var probe = PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.Equal(2, probe.FrameCount);
        Assert.True(input.BytesRead < 256 * 1024);
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }

    /// <summary>Repeated private frames use bounded parser storage rather than one growing elementary-stream and body array.</summary>
    [Fact]
    public void ProbeAllocationsStayBoundedAcrossSixteenMiBOfGeneratedPrivateAudio()
    {
        var frame = Frame(24, 0);
        var elementary = new byte[24 * 2700];
        for (var offset = 0; offset < elementary.Length; offset += frame.Length)
        {
            frame.CopyTo(elementary, offset);
        }
        using var input = new PsmfGeneratedInput(Private(0, elementary), 256);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var probe = PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotNull(probe);
        Assert.Equal(2700 * 256, probe.FrameCount);
        Assert.Equal(256, probe.PacketCount);
        Assert.True(allocated < 4L * 1024 * 1024, $"Metadata allocated {allocated:N0} bytes for bounded generated packets.");
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }

    /// <summary>Second-pass output cancellation keeps the original caller token and leaves the borrowed cursor available for explicit reuse.</summary>
    [Fact]
    public void CancellationDuringOutputPreservesTheOriginalTokenAndBorrowedCursor()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "canceled.oma");
        var bytes = PsmfTestBuilder.Create(2, 568, splitPayload: true);
        using var input = new PsmfGeneratedInput([], 0, bytes.AsSpan(0x800).ToArray(), maximumRead: 7);
        using var cancellation = new CancellationTokenSource();
        input.AfterRead = actual =>
        {
            if (actual.Rewinds >= 1 && File.Exists(path))
            {
                cancellation.Cancel();
            }
        };

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => PsmfAudioExtractor.TryWriteOma(input,
            path, out _, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(File.Exists(path));
        Assert.False(input.Closed);
        input.AfterRead = null;
        Assert.NotNull(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));
    }

    /// <summary>A complete silent container creates no OMA, and malformed complete validation cannot modify an existing destination.</summary>
    [Fact]
    public void SilentAndMalformedInputsDoNotPublishAudio()
    {
        using var directory = new AudioConversionTestDirectory();
        var silentPath = Path.Combine(directory.Path, "silent.oma");
        using var silent = new MemoryStream(PsmfTestBuilder.CreateVideoOnly());
        Assert.True(PsmfAudioExtractor.TryWriteOma(silent, silentPath, out var probe, out var silentError,
            TestContext.Current.CancellationToken), silentError);
        Assert.False(probe.HasAudio);
        Assert.False(File.Exists(silentPath));
        Assert.True(silent.CanRead);
        var priorPath = Path.Combine(directory.Path, "prior.oma");
        byte[] prior = [1, 4, 9];
        File.WriteAllBytes(priorPath, prior);
        using var malformed = new MemoryStream(PsmfTestBuilder.Create(2, 568, truncateAudioBytes: 19));
        Assert.False(PsmfAudioExtractor.TryWriteOma(malformed, priorPath, out _, out var error,
            TestContext.Current.CancellationToken));
        Assert.Contains("partial frame", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(prior, File.ReadAllBytes(priorPath));
        Assert.True(malformed.CanRead);
    }

    /// <summary>Authors literal ATRAC sync, parameter, sequence, and deterministic body bytes independently of the production parser.</summary>
    /// <param name="size">The complete frame extent, including its eight-byte PSMF header.</param>
    /// <param name="sequence">The independently authored sequence and deterministic body pattern.</param>
    /// <returns>The complete stereo 44.1 kHz ATRAC frame.</returns>
    private static byte[] Frame(int size, int sequence)
    {
        var bytes = new byte[size];
        bytes[0] = 0x0F;
        bytes[1] = 0xD0;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), checked((ushort)(0x2800 | (size - 16) / 8)));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), checked((uint)sequence));
        for (var index = 8; index < size; index++)
        {
            bytes[index] = unchecked((byte)((sequence * size + index) * 37 + sequence));
        }
        return bytes;
    }

    /// <summary>Writes a small literal private PES packet with the PSP channel and three-byte private prefix.</summary>
    /// <param name="channel">The exact original private-stream channel.</param>
    /// <param name="elementary">Caller-authored complete or partial ATRAC frame bytes.</param>
    /// <returns>The complete bounded MPEG private packet.</returns>
    private static byte[] Private(byte channel, ReadOnlySpan<byte> elementary)
    {
        var bytes = new byte[13 + elementary.Length];
        bytes[2] = 1;
        bytes[3] = 0xBD;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), checked((ushort)(7 + elementary.Length)));
        bytes[6] = 0x80;
        bytes[9] = channel;
        elementary.CopyTo(bytes.AsSpan(13));
        return bytes;
    }
}
