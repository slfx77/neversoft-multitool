using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>
///     Vicarious Visions' own DS streaming-audio format — the Downhill Jam and
///     Proving Ground soundtracks, 86 minutes of it across 35 files. (American
///     Sk8land ships none: it uses a stock Nintendo SDAT instead.)
///     A 512-byte header, then 4-bit IMA-family ADPCM in fixed 16 KB blocks:
///     <code>
///     0x00 u32 magic      = 'sawh' on disk
///     0x04 u32 blockSize  = 16384
///     0x08 u32 sampleRate = 22019
///     0x0C u32 channels   = 1
///     0x10 u32 0
///     0x14 u32 storedBytes = fileSize - 512 = ceil(dataBytes / 512) * 512
///     0x18 u32 dataBytes   = the payload bytes that carry audio
///     0x1C..0x1FF zero
///     </code>
///     Every constant above holds for all 35 shipped files, and the game's own
///     header WRITER — these carts contain a runtime <c>.hwas</c> recorder — builds
///     the fields in this order and writes 0x200 bytes. <c>dataBytes</c> is always
///     short of a whole block (the last one runs 1,175 to 15,975 bytes) and is odd
///     in 11 files, so the trailing padding must be dropped rather than decoded.
///     <b>Each block restarts the codec.</b> There is no per-block header to say so
///     — which is why an earlier reading took the payload for one continuous stream —
///     but the predictor and step index reset to zero every 16,384 bytes, and the
///     file says so three ways: the first nibble of every block is 0 in 3,500 of
///     3,500 blocks (at half or a quarter of that stride, 56% and 35%); decoding
///     continuously saturates 0.13-2.95% of samples against 0.000-0.021% with the
///     reset; and per-block DC wanders to -12,539 continuously but stays within
///     about ±100 with it.
///     The codec itself was read out of the carts' own ADPCM <b>encoder</b>
///     (Downhill Jam <c>AdpcmEncodeSample</c> @ <c>0x020AE6EC</c>, Proving Ground
///     <c>0x0206D7CC</c>, identical), whose index and step tables sit beside it. The
///     encoder packs the low nibble first and returns one byte per two samples;
///     <see cref="Decode" /> is its exact inverse, which round-trips against it at a
///     mean 99.79% sample match — the ceiling for a lossy codec. No software DECODER
///     exists in any of the three carts: the step table occurs exactly once and every
///     reference to it belongs to the encoder, so playback is presumably the SPU's
///     hardware ADPCM. That leaves one detail unproven, and it is worth stating: the
///     low predictor clamp is taken as -32768 because that is what the encoder uses,
///     while -32767 (the Nitro SDK's) differs on 8.3% of samples by at most 1 LSB.
/// </summary>
public sealed class HwasStream
{
    /// <summary>'sawh' as it sits on disk, read as a little-endian u32.</summary>
    private const uint Magic = 0x68776173;

    private const int HeaderBytes = 512;

    private static readonly short[] StepTable =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230,
        253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327,
        3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
        11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794,
        32767
    ];

    private static readonly int[] IndexTable = [-1, -1, -1, -1, 2, 4, 6, 8];

    private readonly byte[] _data;

    private HwasStream(byte[] data, int blockSize, int sampleRate, int channels, int dataBytes)
    {
        _data = data;
        BlockSize = blockSize;
        SampleRate = sampleRate;
        Channels = channels;
        DataBytes = dataBytes;
    }

    /// <summary>Bytes of payload per codec reset. 16,384 in every shipped file.</summary>
    public int BlockSize { get; }

    public int SampleRate { get; }

    public int Channels { get; }

    /// <summary>Payload bytes that carry audio; the rest of the file is padding.</summary>
    public int DataBytes { get; }

    public int SampleCount => DataBytes * 2;

    public double DurationSeconds =>
        SampleRate > 0 && Channels > 0 ? (double)SampleCount / Channels / SampleRate : 0;

    public static bool IsHwas(ReadOnlySpan<byte> data)
    {
        return data.Length >= HeaderBytes
               && BinaryPrimitives.ReadUInt32LittleEndian(data) == Magic;
    }

    /// <summary>
    ///     Parses the header. Throws <see cref="InvalidDataException" /> when a field
    ///     contradicts the file's own size — the size identities are exact across the
    ///     corpus, so a file that fails one is not this format.
    /// </summary>
    /// <param name="data">Complete original bytes, including the stored padding retained by this array API.</param>
    /// <returns>A parsed stream borrowing the supplied array.</returns>
    public static HwasStream Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var header = ParseHeader(data, data.LongLength);
        return new HwasStream(data, header.BlockSize, header.SampleRate, header.Channels, header.DataBytes);
    }

    /// <summary>Validates the original HWAS fields against the captured complete source extent.</summary>
    /// <param name="data">At least the 512-byte header, borrowed without retaining its storage.</param>
    /// <param name="fileLength">The actual complete encoded extent, including stored padding.</param>
    /// <returns>The declared reset stride, rate, channel count and audio-bearing byte count.</returns>
    /// <exception cref="InvalidDataException">Magic, geometry or the original size identities are invalid.</exception>
    /// <exception cref="OverflowException">The audio-bearing byte count exceeds the existing signed extent.</exception>
    internal static (int BlockSize, int SampleRate, int Channels, int DataBytes) ParseHeader(
        ReadOnlySpan<byte> data, long fileLength)
    {
        if (!IsHwas(data))
        {
            throw new InvalidDataException("Not a Vicarious Visions .hwas stream.");
        }

        var blockSize = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        var channels = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        var storedBytes = BinaryPrimitives.ReadInt64LittleEndian(data[20..]) & 0xFFFFFFFF;
        var dataBytes = BinaryPrimitives.ReadInt64LittleEndian(data[24..]) & 0xFFFFFFFF;

        if (blockSize <= 0 || (blockSize & (blockSize - 1)) != 0)
        {
            throw new InvalidDataException($"hwas block size {blockSize} is not a power of two.");
        }

        if (sampleRate is <= 0 or > 96000)
        {
            throw new InvalidDataException($"hwas sample rate {sampleRate} is out of range.");
        }

        if (channels is not (1 or 2))
        {
            throw new InvalidDataException($"hwas channel count {channels} is not 1 or 2.");
        }

        if (HeaderBytes + storedBytes != fileLength)
        {
            throw new InvalidDataException("hwas stored size does not match the file length.");
        }

        if (dataBytes < 0 || dataBytes > storedBytes)
        {
            throw new InvalidDataException("hwas payload size exceeds the stored size.");
        }

        return (blockSize, sampleRate, channels, checked((int)dataBytes));
    }

    /// <summary>Decodes the whole stream to interleaved PCM16 using the same kernel as bounded conversion.</summary>
    /// <returns>One sample pair per audio-bearing byte, excluding stored padding.</returns>
    public short[] Decode()
    {
        var samples = new short[SampleCount];
        var predictor = 0;
        var index = 0;
        DecodeBytes(_data.AsSpan(HeaderBytes, DataBytes), samples, 0, BlockSize, ref predictor, ref index);
        return samples;
    }

    /// <summary>Writes exact PCM16 words from an already admitted HWAS payload using fixed-size windows.</summary>
    /// <param name="input">Borrowed readable cursor positioned immediately after the complete header.</param>
    /// <param name="output">Borrowed writable PCM destination, left open and without a WAVE header.</param>
    /// <param name="blockSize">The positive power-of-two reset stride returned by header admission.</param>
    /// <param name="dataBytes">The admitted audio-bearing byte count; stored padding is never read or decoded.</param>
    /// <param name="cancellationToken">The original job token, checked between every bounded read and write.</param>
    /// <exception cref="OperationCanceledException">The original job is canceled.</exception>
    /// <exception cref="IOException">Reading, writing or completing an encoded window fails.</exception>
    /// <remarks>Owns no streams and uses 36 KiB of working arrays regardless of soundtrack duration or reset stride.</remarks>
    internal static void WritePcm16(Stream input, Stream output, int blockSize, int dataBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int encodedWindow = 4096;
        var encoded = new byte[encodedWindow];
        var samples = new short[encodedWindow * 2];
        var pcm = new byte[encodedWindow * 2 * sizeof(short)];
        var predictor = 0;
        var index = 0;
        var position = 0;
        while (position < dataBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(encoded.Length, dataBytes - position);
            input.ReadExactly(encoded.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            DecodeBytes(encoded.AsSpan(0, count), samples, position, blockSize, ref predictor, ref index);
            for (var sample = 0; sample < count * 2; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcm.AsSpan(0, count * 2 * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            position += count;
        }
    }

    /// <summary>Decodes each low then high nibble while retaining state between windows and resetting at authored boundaries.</summary>
    /// <param name="encoded">Audio-bearing bytes in original order.</param>
    /// <param name="samples">Storage for two exact signed samples per input byte.</param>
    /// <param name="firstByte">The window's original payload-relative byte offset.</param>
    /// <param name="blockSize">The validated reset stride from the source header.</param>
    /// <param name="predictor">Continuous predictor state except at each reset boundary.</param>
    /// <param name="index">Continuous step-table index except at each reset boundary.</param>
    private static void DecodeBytes(ReadOnlySpan<byte> encoded, Span<short> samples, int firstByte, int blockSize,
        ref int predictor, ref int index)
    {
        for (var offset = 0; offset < encoded.Length; offset++)
        {
            if ((firstByte + offset) % blockSize == 0)
            {
                predictor = 0;
                index = 0;
            }
            var packed = encoded[offset];
            samples[offset * 2] = Step(packed & 0x0F, ref predictor, ref index);
            samples[offset * 2 + 1] = Step(packed >> 4, ref predictor, ref index);
        }
    }

    /// <summary>Advances the source codec using its four separately truncating shifts and original predictor clamp.</summary>
    /// <param name="code">One four-bit encoded sample.</param>
    /// <param name="predictor">Predictor updated and clamped to the signed PCM16 range.</param>
    /// <param name="index">Step index updated and clamped to the existing table.</param>
    /// <returns>The exact next PCM16 sample.</returns>
    private static short Step(int code, ref int predictor, ref int index)
    {
        var step = (int)StepTable[index];

        // Four SEPARATE truncating shifts, exactly as the encoder accumulates them.
        // The common one-liner ((code & 7) * 2 + 1) * step / 8 is NOT equivalent.
        var diff = step >> 3;
        if ((code & 4) != 0)
        {
            diff += step;
        }

        if ((code & 2) != 0)
        {
            diff += step >> 1;
        }

        if ((code & 1) != 0)
        {
            diff += step >> 2;
        }

        predictor += (code & 8) != 0 ? -diff : diff;
        predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
        index = Math.Clamp(index + IndexTable[code & 7], 0, StepTable.Length - 1);
        return (short)predictor;
    }
}
