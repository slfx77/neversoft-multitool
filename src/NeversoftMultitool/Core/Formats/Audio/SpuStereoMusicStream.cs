using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Detection + decode for Neversoft PS2 music streams (THPS3/THPS4/THUG-era
///     MUSIC.WAD payloads): headerless SPU-ADPCM where stereo ships as
///     alternating 0x18000-byte L/R chunks played at 48 kHz.
///     Ground truth is the THUG source (Gel/Music/Ngps): the EE reads
///     MUSIC_IOP_BUFFER_SIZE (192K) sequentially (p_music.cpp:336-340) and the
///     IOP feeds the L voice from the buffer's first half and the R voice from
///     the second (pcm.h MUSIC_L/R_IOP_OFFSET, pcm_com.c DownloadMusic), at
///     DEFAULT_PITCH 0x1000 = 48000 Hz (pcm.h:14). Voice streams play mono at
///     STREAM_PITCH = 22050 Hz (pcm_com.c:19) — the existing headerless default.
///     Empirically confirmed: channel-envelope correlation spikes to 0.86-0.96
///     at 0x18000 on THPS3/THPS4/THUG music vs ~0.1 at every other chunk size
///     in the corpus comparison.
/// </summary>
public static class SpuStereoMusicStream
{
    /// <summary>MUSIC_HALF_IOP_BUFFER_SIZE — one channel's chunk in the stream.</summary>
    public const int ChunkSize = 0x18000;

    /// <summary>DEFAULT_PITCH 0x1000 on SPU2 = native 48 kHz.</summary>
    public const int SampleRate = 48000;

    private const int MinPairs = 2;
    private const int DetectionPairBudget = 24;
    private const int EnvelopeWindow = 1024;
    private const double CorrelationThreshold = 0.55;

    /// <summary>
    ///     True when the headerless stream reads as chunk-interleaved stereo:
    ///     the two de-interleaved channels' loudness envelopes correlate far
    ///     above anything a mono stream produces at this chunk size (a mono
    ///     file's pseudo-channels are ~7.8 s-offset segment collages).
    /// </summary>
    public static bool IsStereoMusic(ReadOnlySpan<byte> data)
    {
        if (data.Length < ChunkSize * 2 * MinPairs)
        {
            return false;
        }

        var pairs = Math.Min(data.Length / (ChunkSize * 2), DetectionPairBudget);
        var (left, right) = SplitChannels(data[..(pairs * ChunkSize * 2)]);

        var leftEnvelope = Envelope(SpuAdpcm.Decode(left));
        var rightEnvelope = Envelope(SpuAdpcm.Decode(right));

        return Pearson(leftEnvelope, rightEnvelope) >= CorrelationThreshold;
    }

    /// <summary>Uses the unchanged twenty-four-pair decision with bounded encoded and per-channel envelope windows.</summary>
    /// <param name="input">The readable, seekable, zero-based source whose lifetime remains with its caller.</param>
    /// <param name="cancellationToken">Checked at the existing bounded-read and detector-completion boundaries.</param>
    /// <returns>The existing envelope-correlation decision for the same complete initial pairs.</returns>
    /// <exception cref="ArgumentException">The input does not support reading and seeking.</exception>
    /// <exception cref="IOException">The original prefix cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled detection.</exception>
    /// <remarks>Every admitted prefix byte is read even after both channel end markers. Decoder work is interleaved
    /// with the original sequential reads, while channel predictor and integer envelope-sum order remain unchanged.</remarks>
    internal static bool IsStereoMusic(Stream input, CancellationToken cancellationToken = default)
    {
        var length = GetInputLength(input, cancellationToken);
        if (length < (long)ChunkSize * 2 * MinPairs)
        {
            return false;
        }
        var pairs = (int)Math.Min(length / (ChunkSize * 2L), DetectionPairBudget);
        var prefixBytes = pairs * ChunkSize * 2;
        var maximumWindows = pairs * ChunkSize / SpuAdpcm.BlockSize * SpuAdpcm.SamplesPerBlock / EnvelopeWindow;
        var encoded = new byte[64 * 1024];
        var leftEnvelope = new double[maximumWindows];
        var rightEnvelope = new double[maximumWindows];
        var left = new SpuStereoDetectionChannel();
        var right = new SpuStereoDetectionChannel();
        Span<short> samples = stackalloc short[SpuAdpcm.SamplesPerBlock];
        input.Position = 0;
        for (var offset = 0; offset < prefixBytes;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(encoded.Length, prefixBytes - offset);
            input.ReadExactly(encoded.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            for (var block = 0; block < count; block += SpuAdpcm.BlockSize)
            {
                var channel = (offset + block) / ChunkSize % 2;
                var source = encoded.AsSpan(block, SpuAdpcm.BlockSize);
                if (channel == 0)
                {
                    left.Append(source, samples, leftEnvelope, EnvelopeWindow);
                }
                else
                {
                    right.Append(source, samples, rightEnvelope, EnvelopeWindow);
                }
            }
            offset += count;
        }
        var result = Pearson(leftEnvelope.AsSpan(0, left.CompletedWindows),
            rightEnvelope.AsSpan(0, right.CompletedWindows)) >= CorrelationThreshold;
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Counts both virtual channels independently and retains first-end and partial-tail semantics.</summary>
    /// <param name="input">The borrowed readable, seekable, zero-based interleaved encoded source.</param>
    /// <param name="cancellationToken">Checked around every bounded channel read and flag scan.</param>
    /// <returns>The shorter decoded channel's frame count, including its first end-marked block.</returns>
    /// <exception cref="InvalidDataException">Either channel has a partial block without an earlier end marker.</exception>
    /// <exception cref="IOException">Original input access fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels counting.</exception>
    internal static long GetDecodedFrameCount(Stream input, CancellationToken cancellationToken = default)
    {
        var length = GetInputLength(input, cancellationToken);
        var left = CountChannelFrames(input, GetChannelLength(length, 0), 0, "left", cancellationToken);
        var right = CountChannelFrames(input, GetChannelLength(length, 1), 1, "right", cancellationToken);
        return Math.Min(left, right);
    }

    /// <summary>Writes bounded interleaved PCM while retaining each channel's predictors across physical chunks.</summary>
    /// <param name="input">The borrowed complete zero-based encoded source.</param>
    /// <param name="output">The caller-owned writable PCM payload destination; no header is emitted or owner released.</param>
    /// <param name="frames">The admitted shorter-channel frame count established by GetDecodedFrameCount.</param>
    /// <param name="cancellationToken">Checked around each bounded read, decode and write.</param>
    /// <exception cref="ArgumentOutOfRangeException">The requested frames cannot fit the complete channel blocks.</exception>
    /// <exception cref="IOException">Reading encoded blocks or writing PCM fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels decoding.</exception>
    internal static void WriteInterleaved(Stream input, Stream output, long frames,
        CancellationToken cancellationToken = default)
    {
        var length = GetInputLength(input, cancellationToken);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        var maximumFrames = Math.Min(GetChannelLength(length, 0), GetChannelLength(length, 1))
            / SpuAdpcm.BlockSize * SpuAdpcm.SamplesPerBlock;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, maximumFrames);
        const int blocksPerWindow = 65536 / (SpuAdpcm.SamplesPerBlock * 2 * sizeof(short));
        var leftEncoded = new byte[blocksPerWindow * SpuAdpcm.BlockSize];
        var rightEncoded = new byte[leftEncoded.Length];
        var pcmBytes = new byte[blocksPerWindow * SpuAdpcm.SamplesPerBlock * 2 * sizeof(short)];
        Span<short> leftSamples = stackalloc short[SpuAdpcm.SamplesPerBlock];
        Span<short> rightSamples = stackalloc short[SpuAdpcm.SamplesPerBlock];
        int leftPrev1 = 0, leftPrev2 = 0, rightPrev1 = 0, rightPrev2 = 0;
        long encodedOffset = 0;
        var remaining = frames;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blockCount = (int)Math.Min(blocksPerWindow,
                remaining / SpuAdpcm.SamplesPerBlock + (remaining % SpuAdpcm.SamplesPerBlock == 0 ? 0 : 1));
            var encodedBytes = blockCount * SpuAdpcm.BlockSize;
            ReadChannelWindow(input, 0, encodedOffset, leftEncoded.AsSpan(0, encodedBytes), cancellationToken);
            ReadChannelWindow(input, 1, encodedOffset, rightEncoded.AsSpan(0, encodedBytes), cancellationToken);
            var writtenBytes = 0;
            for (var block = 0; block < blockCount; block++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var offset = block * SpuAdpcm.BlockSize;
                SpuAdpcm.DecodeBlock(leftEncoded.AsSpan(offset, SpuAdpcm.BlockSize), ref leftPrev1, ref leftPrev2, leftSamples);
                SpuAdpcm.DecodeBlock(rightEncoded.AsSpan(offset, SpuAdpcm.BlockSize), ref rightPrev1, ref rightPrev2, rightSamples);
                var samples = (int)Math.Min(remaining, SpuAdpcm.SamplesPerBlock);
                for (var sample = 0; sample < samples; sample++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(writtenBytes, sizeof(short)), leftSamples[sample]);
                    BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(writtenBytes + sizeof(short), sizeof(short)), rightSamples[sample]);
                    writtenBytes += 2 * sizeof(short);
                }
                remaining -= samples;
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, writtenBytes));
            cancellationToken.ThrowIfCancellationRequested();
            encodedOffset += encodedBytes;
        }
    }

    /// <summary>Gets the complete extent without acquiring or releasing the original source.</summary>
    /// <param name="input">The borrowed zero-based cursor supplied by the existing source adapter.</param>
    /// <param name="cancellationToken">The original request token.</param>
    /// <returns>The readable source's nonnegative extent.</returns>
    /// <exception cref="ArgumentException">The input cannot read or seek.</exception>
    /// <exception cref="IOException">Its extent is unavailable or negative.</exception>
    private static long GetInputLength(Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("Stereo music requires a readable seekable input.", nameof(input));
        }
        var length = input.Length;
        if (length < 0)
        {
            throw new IOException("The stereo music input has a negative extent.");
        }
        return length;
    }

    /// <summary>Maps the original alternating chunk layout to one channel's virtual byte extent.</summary>
    /// <param name="length">The complete interleaved encoded extent.</param>
    /// <param name="channel">Zero for left or one for right.</param>
    /// <returns>That channel's complete and partial bytes, including a final left-only chunk.</returns>
    private static long GetChannelLength(long length, int channel)
    {
        var pairSize = ChunkSize * 2L;
        var pairs = length / pairSize;
        var remaining = length % pairSize;
        var tail = channel == 0 ? Math.Min(remaining, ChunkSize) : Math.Max(0, remaining - ChunkSize);
        return pairs * ChunkSize + tail;
    }

    /// <summary>Scans bounded virtual channel windows until the first end block and validates an otherwise incomplete tail.</summary>
    /// <param name="input">The complete borrowed interleaved source.</param>
    /// <param name="length">This virtual channel's complete extent.</param>
    /// <param name="channel">Zero for left or one for right.</param>
    /// <param name="name">The unchanged channel name used by partial-block diagnostics.</param>
    /// <param name="cancellationToken">Checked around reads and block scans.</param>
    /// <returns>Decoded frames through the first end block or all complete blocks.</returns>
    /// <exception cref="InvalidDataException">A partial tail has no earlier end marker.</exception>
    private static long CountChannelFrames(Stream input, long length, int channel, string name,
        CancellationToken cancellationToken)
    {
        var partial = (int)(length % SpuAdpcm.BlockSize);
        var complete = length - partial;
        var buffer = new byte[65536];
        long frames = 0;
        for (long offset = 0; offset < complete;)
        {
            var count = (int)Math.Min(buffer.Length, complete - offset);
            ReadChannelWindow(input, channel, offset, buffer.AsSpan(0, count), cancellationToken);
            for (var block = 0; block < count; block += SpuAdpcm.BlockSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                frames += SpuAdpcm.SamplesPerBlock;
                if ((buffer[block + 1] & SpuAdpcm.FlagEnd) != 0)
                {
                    return frames;
                }
            }
            offset += count;
        }
        if (partial != 0)
        {
            throw new InvalidDataException($"Stereo music {name} channel has a {partial}-byte partial " +
                "SPU-ADPCM block without an earlier end marker.");
        }
        return frames;
    }

    /// <summary>Reads a bounded virtual-channel window across physical chunk boundaries without splitting the input into arrays.</summary>
    /// <param name="input">The borrowed complete encoded cursor.</param>
    /// <param name="channel">Zero for left or one for right.</param>
    /// <param name="offset">The byte offset in the virtual channel.</param>
    /// <param name="destination">The bounded caller-owned destination.</param>
    /// <param name="cancellationToken">Checked before and after every physical read.</param>
    /// <exception cref="IOException">A required original channel range cannot be read.</exception>
    private static void ReadChannelWindow(Stream input, int channel, long offset, Span<byte> destination,
        CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var withinChunk = (int)(offset % ChunkSize);
            var count = Math.Min(destination.Length - filled, ChunkSize - withinChunk);
            input.Position = offset / ChunkSize * (ChunkSize * 2L) + channel * (long)ChunkSize + withinChunk;
            input.ReadExactly(destination.Slice(filled, count));
            cancellationToken.ThrowIfCancellationRequested();
            offset += count;
            filled += count;
        }
    }

    /// <summary>Decodes the full stream to interleaved L/R 16-bit PCM.</summary>
    public static short[] DecodeInterleaved(ReadOnlySpan<byte> data)
    {
        var (left, right) = SplitChannels(data);
        ValidateChannelTail(left, "left");
        ValidateChannelTail(right, "right");
        var leftPcm = SpuAdpcm.Decode(left);
        var rightPcm = SpuAdpcm.Decode(right);

        // The final file chunk can be L-only (the song ends mid-pair) —
        // truncate to the shorter channel rather than emitting a lopsided tail.
        var frames = Math.Min(leftPcm.Length, rightPcm.Length);
        var pcm = new short[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            pcm[i * 2] = leftPcm[i];
            pcm[i * 2 + 1] = rightPcm[i];
        }

        return pcm;
    }

    private static void ValidateChannelTail(ReadOnlySpan<byte> data, string channelName)
    {
        var partialBytes = data.Length % SpuAdpcm.BlockSize;
        if (partialBytes == 0)
        {
            return;
        }

        var completeBytes = data.Length - partialBytes;
        for (var offset = 0; offset < completeBytes; offset += SpuAdpcm.BlockSize)
        {
            if ((data[offset + 1] & SpuAdpcm.FlagEnd) != 0)
            {
                return;
            }
        }

        throw new InvalidDataException(
            $"Stereo music {channelName} channel has a {partialBytes}-byte partial " +
            "SPU-ADPCM block without an earlier end marker.");
    }

    /// <summary>Estimated duration in seconds (per-channel samples at 48 kHz).</summary>
    public static double EstimateDuration(long fileLength)
    {
        var pairSize = (long)ChunkSize * 2;
        var fullPairs = fileLength / pairSize;
        var remainder = fileLength - fullPairs * pairSize;
        var leftTail = Math.Min(remainder, ChunkSize);
        var rightTail = remainder - leftTail;
        var leftBytes = fullPairs * ChunkSize + leftTail;
        var rightBytes = fullPairs * ChunkSize + rightTail;
        var completeBlocksPerChannel = Math.Min(leftBytes, rightBytes) / SpuAdpcm.BlockSize;
        var samplesPerChannel = completeBlocksPerChannel * SpuAdpcm.SamplesPerBlock;
        return samplesPerChannel / (double)SampleRate;
    }

    private static (byte[] Left, byte[] Right) SplitChannels(ReadOnlySpan<byte> data)
    {
        var pairSize = ChunkSize * 2;
        var fullPairs = data.Length / pairSize;
        var remainder = data.Length - fullPairs * pairSize;
        var leftTail = Math.Min(remainder, ChunkSize);
        var rightTail = remainder - leftTail;

        var left = new byte[fullPairs * ChunkSize + leftTail];
        var right = new byte[fullPairs * ChunkSize + rightTail];

        for (var i = 0; i < fullPairs; i++)
        {
            data.Slice(i * pairSize, ChunkSize).CopyTo(left.AsSpan(i * ChunkSize));
            data.Slice(i * pairSize + ChunkSize, ChunkSize).CopyTo(right.AsSpan(i * ChunkSize));
        }

        if (leftTail > 0)
        {
            data.Slice(fullPairs * pairSize, leftTail).CopyTo(left.AsSpan(fullPairs * ChunkSize));
        }

        if (rightTail > 0)
        {
            data.Slice(fullPairs * pairSize + ChunkSize, rightTail).CopyTo(right.AsSpan(fullPairs * ChunkSize));
        }

        return (left, right);
    }

    private static double[] Envelope(short[] samples)
    {
        var windows = samples.Length / EnvelopeWindow;
        var envelope = new double[windows];
        for (var w = 0; w < windows; w++)
        {
            long sum = 0;
            var start = w * EnvelopeWindow;
            for (var i = 0; i < EnvelopeWindow; i++)
            {
                sum += Math.Abs((int)samples[start + i]);
            }

            envelope[w] = sum / (double)EnvelopeWindow;
        }

        return envelope;
    }

    private static double Pearson(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var n = Math.Min(a.Length, b.Length);
        if (n < 8)
        {
            return 0.0;
        }

        double meanA = 0, meanB = 0;
        for (var i = 0; i < n; i++)
        {
            meanA += a[i];
            meanB += b[i];
        }

        meanA /= n;
        meanB /= n;

        double cov = 0, varA = 0, varB = 0;
        for (var i = 0; i < n; i++)
        {
            var da = a[i] - meanA;
            var db = b[i] - meanB;
            cov += da * db;
            varA += da * da;
            varB += db * db;
        }

        return varA > 0 && varB > 0 ? cov / Math.Sqrt(varA * varB) : 0.0;
    }
}
