using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Shared SPU-ADPCM decoder used by both VAB (PS1 sound banks) and standalone VAG audio files.
///     SPU-ADPCM uses 16-byte blocks encoding 28 PCM samples each.
///     Block format: byte 0 = shift|filter, byte 1 = flags, bytes 2-15 = 28 nibble samples.
///     SPU supports 5 filter coefficients (0-4), unlike CD-XA which only uses 0-3.
/// </summary>
public static class SpuAdpcm
{
    public const int BlockSize = 16;
    public const int SamplesPerBlock = 28;

    /// <summary>
    ///     Flags in byte[1] of each ADPCM block.
    /// </summary>
    public const byte FlagEnd = 0x01; // End of stream

    public const byte FlagLoopStart = 0x04; // Loop start marker
    public const byte FlagLoop = 0x02; // Loop (jump to loop start on end)

    // SPU-ADPCM filter coefficients (f0, f1) scaled by 1/64
    private static readonly int[] F0 = [0, 60, 115, 98, 122];
    private static readonly int[] F1 = [0, 0, -52, -55, -60];

    /// <summary>
    ///     Counts the PCM samples the decoder will emit without allocating the
    ///     decoded buffer. Padding after the first end-marked block is not part
    ///     of the authored timeline.
    /// </summary>
    public static long CountDecodedSamples(ReadOnlySpan<byte> data)
    {
        var blockCount = data.Length / BlockSize;
        long samples = 0;

        for (var blockIndex = 0; blockIndex < blockCount; blockIndex++)
        {
            var block = data.Slice(blockIndex * BlockSize, BlockSize);
            samples += SamplesPerBlock;
            if ((block[1] & FlagEnd) != 0)
            {
                break;
            }
        }

        return samples;
    }

    /// <summary>Streaming counterpart used by file and bank metadata probes.</summary>
    internal static long CountDecodedSamples(Stream stream, long byteCount)
    {
        const int bufferSize = BlockSize * 256;
        Span<byte> buffer = stackalloc byte[bufferSize];
        var remainingBlocks = byteCount / BlockSize;
        long samples = 0;

        while (remainingBlocks > 0)
        {
            var blocksToRead = (int)Math.Min(remainingBlocks, bufferSize / BlockSize);
            var bytesToRead = blocksToRead * BlockSize;
            stream.ReadExactly(buffer[..bytesToRead]);

            for (var blockIndex = 0; blockIndex < blocksToRead; blockIndex++)
            {
                samples += SamplesPerBlock;
                if ((buffer[blockIndex * BlockSize + 1] & FlagEnd) != 0)
                {
                    return samples;
                }
            }

            remainingBlocks -= blocksToRead;
        }

        return samples;
    }

    /// <summary>
    ///     Decodes a sequence of SPU-ADPCM blocks into 16-bit PCM samples.
    ///     Stops at end-of-stream flag or end of data.
    /// </summary>
    public static short[] Decode(ReadOnlySpan<byte> data)
    {
        var blockCount = data.Length / BlockSize;
        var samples = new List<short>(blockCount * SamplesPerBlock);
        int prev1 = 0, prev2 = 0;

        for (var b = 0; b < blockCount; b++)
        {
            var block = data.Slice(b * BlockSize, BlockSize);
            var flags = block[1];

            DecodeBlock(block, ref prev1, ref prev2, samples);

            if ((flags & FlagEnd) != 0)
            {
                break;
            }
        }

        return samples.ToArray();
    }

    /// <summary>
    ///     Decodes a single 16-byte SPU-ADPCM block, appending 28 PCM samples to the output list.
    ///     Maintains prev1/prev2 state across consecutive blocks.
    /// </summary>
    /// <param name="block">The borrowed sixteen-byte block; its end flags remain a caller responsibility.</param>
    /// <param name="prev1">The most recent signed predictor sample, updated in nibble order.</param>
    /// <param name="prev2">The preceding signed predictor sample, updated in nibble order.</param>
    /// <param name="output">The existing caller-owned list receiving twenty-eight exact samples.</param>
    public static void DecodeBlock(ReadOnlySpan<byte> block, ref int prev1, ref int prev2, List<short> output)
    {
        GetBlockCoefficients(block, out var shift, out var f0, out var f1);
        for (var i = 2; i < BlockSize; i++)
        {
            var packed = block[i];
            output.Add(DecodeSample(packed & 0x0F, shift, f0, f1, ref prev1, ref prev2));
            output.Add(DecodeSample(packed >> 4, shift, f0, f1, ref prev1, ref prev2));
        }
    }

    /// <summary>Decodes one complete block into a borrowed sample window using the same scalar math as the list API.</summary>
    /// <param name="block">The borrowed sixteen-byte block.</param>
    /// <param name="prev1">The preceding block's latest signed predictor sample.</param>
    /// <param name="prev2">The preceding block's next-latest signed predictor sample.</param>
    /// <param name="output">At least twenty-eight sample slots; additional slots remain unchanged.</param>
    /// <exception cref="ArgumentException">The sample destination is shorter than one decoded block.</exception>
    /// <remarks>Low nibbles precede high nibbles. This method does not interpret end or loop flags.</remarks>
    internal static void DecodeBlock(ReadOnlySpan<byte> block, ref int prev1, ref int prev2, Span<short> output)
    {
        if (output.Length < SamplesPerBlock)
        {
            throw new ArgumentException("SPU sample destination must contain one complete block.", nameof(output));
        }
        GetBlockCoefficients(block, out var shift, out var f0, out var f1);
        var sample = 0;
        for (var i = 2; i < BlockSize; i++)
        {
            var packed = block[i];
            output[sample++] = DecodeSample(packed & 0x0F, shift, f0, f1, ref prev1, ref prev2);
            output[sample++] = DecodeSample(packed >> 4, shift, f0, f1, ref prev1, ref prev2);
        }
    }

    /// <summary>Writes complete mono SPU blocks with retained predictors and exact little-endian sample bits.</summary>
    /// <param name="input">The borrowed seekable prepared SPU input.</param>
    /// <param name="offset">The prepared payload's zero-based offset.</param>
    /// <param name="frames">The existing count through the first end-marked block, excluding a partial trailing block.</param>
    /// <param name="output">The borrowed output receiving sample bytes after its existing WAV header.</param>
    /// <param name="cancellationToken">Checked around every bounded input, decoding and output window.</param>
    /// <exception cref="IOException">Original input or output access fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static void WriteMonoSamples(Stream input, long offset, long frames, Stream output,
        CancellationToken cancellationToken)
    {
        const int blocksPerWindow = 64 * 1024 / (SpuAdpcm.SamplesPerBlock * sizeof(short));
        var windowBlocks = (int)Math.Min(frames / SpuAdpcm.SamplesPerBlock, blocksPerWindow);
        var encoded = new byte[windowBlocks * SpuAdpcm.BlockSize];
        var samples = new short[windowBlocks * SpuAdpcm.SamplesPerBlock];
        var pcmBytes = new byte[samples.Length * sizeof(short)];
        input.Position = offset;
        var remainingBlocks = frames / SpuAdpcm.SamplesPerBlock;
        var prev1 = 0;
        var prev2 = 0;
        while (remainingBlocks > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blocks = (int)Math.Min(remainingBlocks, windowBlocks);
            input.ReadExactly(encoded.AsSpan(0, blocks * SpuAdpcm.BlockSize));
            cancellationToken.ThrowIfCancellationRequested();
            for (var block = 0; block < blocks; block++)
            {
                SpuAdpcm.DecodeBlock(encoded.AsSpan(block * SpuAdpcm.BlockSize, SpuAdpcm.BlockSize),
                    ref prev1, ref prev2, samples.AsSpan(block * SpuAdpcm.SamplesPerBlock, SpuAdpcm.SamplesPerBlock));
            }
            var count = blocks * SpuAdpcm.SamplesPerBlock;
            for (var sample = 0; sample < count; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, count * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            remainingBlocks -= blocks;
        }
    }

    /// <summary>Applies the existing invalid-shift and invalid-filter fallbacks to one block header.</summary>
    /// <param name="block">The borrowed block containing the original shift/filter byte.</param>
    /// <param name="shift">The original low-nibble shift, falling back to nine when it exceeds twelve.</param>
    /// <param name="f0">The original latest-predictor filter coefficient.</param>
    /// <param name="f1">The original previous-predictor filter coefficient.</param>
    private static void GetBlockCoefficients(ReadOnlySpan<byte> block, out int shift, out int f0, out int f1)
    {
        var shiftFilter = block[0];
        shift = shiftFilter & 0x0F;
        if (shift > 12)
        {
            shift = 9;
        }

        var filter = (shiftFilter >> 4) & 0x0F;
        if (filter > 4)
        {
            filter = 0;
        }

        f0 = F0[filter];
        f1 = F1[filter];
    }

    /// <summary>Decodes one signed nibble with the original separate predictor shifts and signed-sample saturation.</summary>
    /// <param name="nibble">The original unsigned four-bit sample value.</param>
    /// <param name="shift">The validated block shift.</param>
    /// <param name="f0">The latest-predictor coefficient scaled by sixty-four.</param>
    /// <param name="f1">The preceding-predictor coefficient scaled by sixty-four.</param>
    /// <param name="prev1">The latest sample, replaced by this sample.</param>
    /// <param name="prev2">The preceding sample, replaced by the old latest sample.</param>
    /// <returns>The same clamped PCM16 value as the original list decoder.</returns>
    private static short DecodeSample(int nibble, int shift, int f0, int f1, ref int prev1, ref int prev2)
    {
        if (nibble >= 8)
        {
            nibble -= 16;
        }
        var sample = (nibble << (12 - shift)) + ((f0 * prev1) >> 6) + ((f1 * prev2) >> 6);
        sample = Math.Clamp(sample, short.MinValue, short.MaxValue);
        prev2 = prev1;
        prev1 = sample;
        return (short)sample;
    }
}
