using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>
///     Nintendo Nitro SDK <c>SWAV</c> wave — the one standard-format asset the
///     Vicarious Visions DS carts kept: 1,405 of them ship inside the GOB
///     container, all wave type 2 (IMA-ADPCM) at 11025-22050 Hz.
///     Layout: a 16-byte Nitro file header (<c>SWAV</c>, BOM <c>0xFEFF</c>,
///     version, file size, header size, block count) then a single <c>DATA</c>
///     block:
///     <c>
///         {u8 waveType, u8 loop, u16 sampleRate, u16 time, u16 loopStart,
///         u32 loopLength}
///     </c>
///     followed by the samples. <c>loopStart</c> and
///     <c>loopLength</c> are counted in 32-BIT WORDS, not samples or bytes, so the
///     payload is <c>(loopStart + loopLength) * 4</c> bytes — which is how the
///     parser cross-checks the DATA size it was handed.
/// </summary>
public sealed class SwavFile
{
    private const int FileHeaderSize = 16;
    private const int WaveInfoSize = 12;

    private SwavFile(NitroWaveType waveType, bool loops, int sampleRate, int loopStartWords,
        int loopLengthWords, byte[] payload)
    {
        WaveType = waveType;
        Loops = loops;
        SampleRate = sampleRate;
        LoopStartWords = loopStartWords;
        LoopLengthWords = loopLengthWords;
        Payload = payload;
    }

    public NitroWaveType WaveType { get; }
    public bool Loops { get; }
    public int SampleRate { get; }
    public int LoopStartWords { get; }
    public int LoopLengthWords { get; }

    /// <summary>Raw encoded samples (ADPCM nibbles, or PCM8/PCM16).</summary>
    public byte[] Payload { get; }

    public static bool IsSwav(ReadOnlySpan<byte> data)
    {
        return data.Length >= FileHeaderSize + 8 && data[..4].SequenceEqual("SWAV"u8);
    }

    public static SwavFile Parse(ReadOnlySpan<byte> data)
    {
        var headerSize = ReadFileHeader(data, data.Length);
        var blockSize = ReadDataHeader(data.Slice(headerSize, 8), headerSize, data.Length);
        var header = ReadWaveInfo(data.Slice(headerSize + 8, WaveInfoSize), headerSize + 8 + WaveInfoSize,
            checked((int)(blockSize - 8 - WaveInfoSize)));
        return new SwavFile(header.WaveType, header.Loops, header.SampleRate, header.LoopStartWords,
            header.LoopLengthWords, data.Slice(header.DataOffset, header.PayloadBytes).ToArray());
    }

    /// <summary>Reads only fixed header portions while preserving the array parser's validation order and payload identity.</summary>
    /// <param name="input">Borrowed seekable complete SWAV source, interpreted from absolute byte zero.</param>
    /// <param name="cancellationToken">Cancels before seeking and between partial header reads.</param>
    /// <returns>Validated source interpretation without copying the payload or a variable-size header gap.</returns>
    internal static SwavHeader ReadHeader(Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("SWAV input must be readable and seekable.", nameof(input));
        }
        var length = input.Length;
        if (length < FileHeaderSize + 8)
        {
            throw new InvalidDataException("Not a SWAV wave (missing the SWAV magic).");
        }
        Span<byte> fileHeader = stackalloc byte[FileHeaderSize];
        ReadAt(input, 0, fileHeader, cancellationToken);
        var headerSize = ReadFileHeader(fileHeader, length);
        Span<byte> blockHeader = stackalloc byte[8];
        ReadAt(input, headerSize, blockHeader, cancellationToken);
        var blockSize = ReadDataHeader(blockHeader, headerSize, length);
        Span<byte> waveInfo = stackalloc byte[WaveInfoSize];
        ReadAt(input, headerSize + 8, waveInfo, cancellationToken);
        return ReadWaveInfo(waveInfo, headerSize + 8 + WaveInfoSize, checked((int)(blockSize - 8 - WaveInfoSize)));
    }

    /// <summary>Writes bounded mono PCM16 windows from the original payload without taking ownership of either stream.</summary>
    /// <param name="input">Borrowed seekable source used to read the validated header.</param>
    /// <param name="output">Borrowed writable destination receiving raw little-endian PCM16 samples.</param>
    /// <param name="header">The exact validated SWAV interpretation and absolute payload location.</param>
    /// <param name="cancellationToken">Cancels between bounded reads, conversion windows and output writes.</param>
    internal static void WritePcm16(Stream input, Stream output, SwavHeader header, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("PCM output must be writable.", nameof(output));
        }
        var cursor = new NitroWaveCursor(input, header.WaveType);
        cursor.Reset(header.DataOffset, header.PayloadBytes);
        var samples = new short[8192];
        var pcm = new byte[samples.Length * sizeof(short)];
        int count;
        while ((count = cursor.Read(samples, cancellationToken)) != 0)
        {
            for (var sample = 0; sample < count; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcm.AsSpan(0, count * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Validates the original file magic and variable DATA-header offset using the complete source extent.</summary>
    private static int ReadFileHeader(ReadOnlySpan<byte> data, long length)
    {
        if (length < FileHeaderSize + 8 || !data[..4].SequenceEqual("SWAV"u8))
        {
            throw new InvalidDataException("Not a SWAV wave (missing the SWAV magic).");
        }

        var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        if (headerSize < FileHeaderSize || headerSize + 8 > length)
        {
            throw new InvalidDataException($"SWAV header size {headerSize} is outside the file.");
        }
        return headerSize;
    }

    /// <summary>Validates DATA recognition and its extent before reading the fixed wave information.</summary>
    private static uint ReadDataHeader(ReadOnlySpan<byte> block, int headerSize, long length)
    {
        if (!block[..4].SequenceEqual("DATA"u8))
        {
            throw new InvalidDataException("SWAV is missing its DATA block.");
        }

        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        if (blockSize < 8 + WaveInfoSize || headerSize + (long)blockSize > length)
        {
            throw new InvalidDataException($"SWAV DATA block size {blockSize} is outside the file.");
        }
        return blockSize;
    }

    /// <summary>Preserves the original encoding, sample-rate and payload-word identity checks in their original order.</summary>
    private static SwavHeader ReadWaveInfo(ReadOnlySpan<byte> info, int dataOffset, int payloadBytes)
    {
        var waveType = (NitroWaveType)info[0];
        if (waveType is not (NitroWaveType.Pcm8 or NitroWaveType.Pcm16 or NitroWaveType.Adpcm))
        {
            throw new InvalidDataException($"SWAV wave type {info[0]} is not one of PCM8/PCM16/ADPCM.");
        }

        var loops = info[1] != 0;
        var sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(info[2..]);
        var loopStart = BinaryPrimitives.ReadUInt16LittleEndian(info[6..]);
        var loopLength = BinaryPrimitives.ReadUInt32LittleEndian(info[8..]);
        if (sampleRate == 0)
        {
            throw new InvalidDataException("SWAV declares a zero sample rate.");
        }

        // loopStart+loopLength are 32-bit word counts; they must describe exactly
        // the payload the DATA block carries.
        var declared = ((long)loopStart + loopLength) * 4;
        if (declared != payloadBytes)
        {
            throw new InvalidDataException(
                $"SWAV declares {declared} payload bytes (loopStart {loopStart} + loopLength {loopLength} words) " +
                $"but its DATA block carries {payloadBytes}.");
        }

        return new SwavHeader(waveType, loops, sampleRate, loopStart, checked((int)loopLength), dataOffset, payloadBytes);
    }

    /// <summary>Reads one fixed source portion with cancellation boundaries between partial reads.</summary>
    private static void ReadAt(Stream input, long position, Span<byte> destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = position;
        var read = 0;
        while (read < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = input.Read(destination[read..]);
            if (count == 0)
            {
                throw new EndOfStreamException("SWAV header ended before its declared extent.");
            }
            read += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Decodes the wave to interleaved mono PCM16.</summary>
    public short[] Decode()
    {
        return DecodeWave(WaveType, Payload);
    }

    /// <summary>Shared PCM8/PCM16/ADPCM decode used by SWAV and STRM blocks alike.</summary>
    internal static short[] DecodeWave(NitroWaveType waveType, ReadOnlySpan<byte> payload)
    {
        switch (waveType)
        {
            case NitroWaveType.Pcm8:
                {
                    var samples = new short[payload.Length];
                    DecodePcm(waveType, payload, samples);
                    return samples;
                }

            case NitroWaveType.Pcm16:
                {
                    var samples = new short[payload.Length / 2];
                    DecodePcm(waveType, payload, samples);
                    return samples;
                }

            default:
                {
                    var samples = new short[NitroAdpcm.SampleCount(payload.Length)];
                    var written = NitroAdpcm.Decode(payload, samples);
                    return written == samples.Length ? samples : samples[..written];
                }
        }
    }

    /// <summary>Converts the shared PCM8/PCM16 sample kernel into caller-owned storage, ignoring incomplete words.</summary>
    /// <param name="waveType">One of the two PCM wave encodings.</param>
    /// <param name="payload">Original signed PCM8 or little-endian PCM16 bytes.</param>
    /// <param name="destination">Storage that may clip the source sample count.</param>
    /// <returns>The exact number of complete samples written.</returns>
    internal static int DecodePcm(NitroWaveType waveType, ReadOnlySpan<byte> payload, Span<short> destination)
    {
        var count = Math.Min(destination.Length, waveType == NitroWaveType.Pcm8 ? payload.Length : payload.Length / sizeof(short));
        for (var sample = 0; sample < count; sample++)
        {
            destination[sample] = waveType == NitroWaveType.Pcm8
                ? (short)((sbyte)payload[sample] << 8)
                : BinaryPrimitives.ReadInt16LittleEndian(payload[(sample * sizeof(short))..]);
        }
        return count;
    }
}
