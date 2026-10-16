using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>
///     Nintendo Nitro SDK <c>STRM</c> streamed audio. American Sk8land ships its
///     whole 62-minute soundtrack this way — 30 tracks, 40 MB, inside the
///     <c>sound_stream.sdat</c> archive in the cart's Nitro filesystem, with real
///     names (<c>STRM_DRUMS_OF_FIRE</c>, <c>STRM_CALIFORNIA</c>, …) in the SDAT's
///     SYMB block.
///     <c>HEAD</c> layout after the 16-byte Nitro file header:
///     <code>
///     0x18 u8  waveType (0 PCM8 / 1 PCM16 / 2 ADPCM)
///     0x19 u8  loop
///     0x1A u8  channels
///     0x1B u8  reserved
///     0x1C u16 sampleRate
///     0x1E u16 time            (ARM7 timer reload)
///     0x20 u32 loopOffset
///     0x24 u32 sampleCount
///     0x28 u32 dataOffset      (absolute; the DATA block's payload)
///     0x2C u32 blockCount
///     0x30 u32 blockLength     (bytes, PER CHANNEL)
///     0x34 u32 samplesPerBlock
///     0x38 u32 lastBlockLength
///     0x3C u32 lastBlockSamples
///     </code>
///     The field reading is not assumed — it is pinned by an arithmetic identity
///     that holds for all 30 corpus tracks:
///     <c>(blockCount - 1) * samplesPerBlock + lastBlockSamples == sampleCount</c>.
///     Blocks are stored channel-interleaved (every channel's block N in turn),
///     and each ADPCM block re-seeds its own predictor, so a block is decodable on
///     its own.
/// </summary>
public sealed class StrmFile
{
    private const int FileHeaderSize = 16;

    private readonly byte[] _data;

    /// <summary>Retains the caller's encoded bytes and the validated stream geometry.</summary>
    private StrmFile(StrmHeader header, byte[] data)
    {
        WaveType = header.WaveType;
        Loops = header.Loops;
        Channels = header.Channels;
        SampleRate = header.SampleRate;
        SampleCount = header.SampleCount;
        DataOffset = header.DataOffset;
        BlockCount = header.BlockCount;
        BlockLength = header.BlockLength;
        SamplesPerBlock = header.SamplesPerBlock;
        LastBlockLength = header.LastBlockLength;
        LastBlockSamples = header.LastBlockSamples;
        _data = data;
    }

    public NitroWaveType WaveType { get; }
    public bool Loops { get; }
    public int Channels { get; }
    public int SampleRate { get; }
    public int SampleCount { get; }
    public int DataOffset { get; }
    public int BlockCount { get; }
    public int BlockLength { get; }
    public int SamplesPerBlock { get; }
    public int LastBlockLength { get; }
    public int LastBlockSamples { get; }

    public double DurationSeconds => SampleRate > 0 ? (double)SampleCount / SampleRate : 0;

    public static bool IsStrm(ReadOnlySpan<byte> data)
    {
        return data.Length >= 0x40 && data[..4].SequenceEqual("STRM"u8);
    }

    /// <summary>Validates a STRM file while retaining its encoded bytes for the array decoder.</summary>
    /// <param name="data">The complete encoded file, retained without copying.</param>
    /// <returns>The validated stream metadata and encoded data.</returns>
    /// <exception cref="InvalidDataException">The stream header or block layout is invalid.</exception>
    public static StrmFile Parse(byte[] data)
    {
        if (!IsStrm(data))
        {
            throw new InvalidDataException("Not a STRM stream (missing the STRM magic).");
        }

        using var input = new MemoryStream(data, writable: false);
        return new StrmFile(ReadHeader(input, CancellationToken.None), data);
    }

    /// <summary>Reads STRM metadata without buffering its encoded audio or variable header gap.</summary>
    /// <param name="input">A borrowed seekable file whose absolute offsets begin at zero.</param>
    /// <param name="token">Cancels header reads.</param>
    /// <returns>Validated channel, codec, and block geometry.</returns>
    /// <exception cref="InvalidDataException">The header or declared block layout is invalid.</exception>
    /// <exception cref="EndOfStreamException">The input ends during a header read.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static StrmHeader ReadHeader(Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fileLength = input.Length;
        Span<byte> headerBytes = stackalloc byte[0x40];
        if (fileLength < headerBytes.Length)
        {
            throw new InvalidDataException("Not a STRM stream (missing the STRM magic).");
        }

        input.Position = 0;
        ReadHeaderBytes(input, headerBytes, token);
        if (!IsStrm(headerBytes))
        {
            throw new InvalidDataException("Not a STRM stream (missing the STRM magic).");
        }

        var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(headerBytes[12..]);
        if (headerSize < FileHeaderSize || headerSize + 8 > fileLength)
        {
            throw new InvalidDataException($"STRM header size {headerSize} is outside the file.");
        }

        Span<byte> blockMagic = stackalloc byte[4];
        input.Position = headerSize;
        ReadHeaderBytes(input, blockMagic, token);
        if (!blockMagic.SequenceEqual("HEAD"u8))
        {
            throw new InvalidDataException("STRM is missing its HEAD block.");
        }

        var waveType = (NitroWaveType)headerBytes[0x18];
        if (waveType is not (NitroWaveType.Pcm8 or NitroWaveType.Pcm16 or NitroWaveType.Adpcm))
        {
            throw new InvalidDataException($"STRM wave type {headerBytes[0x18]} is not one of PCM8/PCM16/ADPCM.");
        }

        var loops = headerBytes[0x19] != 0;
        int channels = headerBytes[0x1A];
        var sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(headerBytes[0x1C..]);
        var sampleCount = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x24..]);
        var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x28..]);
        var blockCount = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x2C..]);
        var blockLength = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x30..]);
        var samplesPerBlock = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x34..]);
        var lastBlockLength = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x38..]);
        var lastBlockSamples = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[0x3C..]);

        if (channels is < 1 or > 2)
        {
            throw new InvalidDataException($"STRM declares {channels} channels.");
        }

        if (sampleRate == 0)
        {
            throw new InvalidDataException("STRM declares a zero sample rate.");
        }

        if (blockCount == 0 || blockLength == 0)
        {
            throw new InvalidDataException("STRM declares no audio blocks.");
        }

        if (dataOffset > fileLength)
        {
            throw new InvalidDataException($"STRM data offset {dataOffset} is outside the file.");
        }

        // The identity that pins the whole field reading.
        var declared = (long)(blockCount - 1) * samplesPerBlock + lastBlockSamples;
        if (declared != sampleCount)
        {
            throw new InvalidDataException(
                $"STRM block table describes {declared} samples but the header declares {sampleCount}.");
        }

        var needed = dataOffset + (long)(blockCount - 1) * blockLength * channels
                                + lastBlockLength * channels;
        if (needed > fileLength + 1) // the corpus pads the final block by at most a byte
        {
            throw new InvalidDataException(
                $"STRM audio data needs {needed} bytes but the file is {fileLength}.");
        }

        return new StrmHeader(waveType, loops, channels, sampleRate, checked((int)sampleCount),
            checked((int)dataOffset), checked((int)blockCount), checked((int)blockLength),
            checked((int)samplesPerBlock), checked((int)lastBlockLength), checked((int)lastBlockSamples));
    }

    /// <summary>Writes declared interleaved PCM16 frames using fixed windows and independent channel cursors.</summary>
    /// <param name="input">The borrowed seekable encoded file described by <paramref name="header"/>.</param>
    /// <param name="output">The borrowed destination for raw little-endian PCM16 samples.</param>
    /// <param name="header">Validated STRM metadata, including the declared frame count.</param>
    /// <param name="token">Cancels block reads and PCM writes.</param>
    /// <remarks>Each block resets its decoder. Missing decoded samples are zero-filled; excess samples are clipped.
    /// Neither stream is disposed. Working buffers do not grow with authored block or soundtrack size.</remarks>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static void WritePcm16(Stream input, Stream output, StrmHeader header, CancellationToken token)
    {
        const int windowFrames = 2048;
        token.ThrowIfCancellationRequested();
        var cursors = new NitroWaveCursor[header.Channels];
        for (var channel = 0; channel < cursors.Length; channel++)
        {
            cursors[channel] = new NitroWaveCursor(input, header.WaveType);
        }

        var samples = new short[windowFrames * header.Channels];
        var encoded = new byte[windowFrames * header.Channels * sizeof(short)];
        long blockOffset = header.DataOffset;
        for (var block = 0; block < header.BlockCount; block++)
        {
            token.ThrowIfCancellationRequested();
            var last = block == header.BlockCount - 1;
            var length = last ? header.LastBlockLength : header.BlockLength;
            var blockFrames = last ? header.LastBlockSamples : header.SamplesPerBlock;
            for (var channel = 0; channel < cursors.Length; channel++)
            {
                var start = blockOffset + (long)channel * length;
                var available = (int)Math.Max(0, Math.Min(length, input.Length - start));
                // Reset even empty blocks: the array decoder also validates each channel's start offset.
                cursors[channel].Reset(start, available);
            }

            for (var frame = 0; frame < blockFrames;)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(windowFrames, blockFrames - frame);
                for (var channel = 0; channel < cursors.Length; channel++)
                {
                    var channelSamples = samples.AsSpan(channel * windowFrames, count);
                    var read = cursors[channel].Read(channelSamples, token);
                    channelSamples[read..].Clear();
                }

                InterleaveWindow(samples, encoded, count, header.Channels, windowFrames);

                token.ThrowIfCancellationRequested();
                output.Write(encoded.AsSpan(0, count * header.Channels * sizeof(short)));
                token.ThrowIfCancellationRequested();
                frame += count;
            }

            blockOffset += (long)length * header.Channels;
        }
    }

    /// <summary>Serializes a fixed window of planar channel samples as interleaved little-endian PCM16.</summary>
    /// <param name="samples">Planar channel windows in caller-owned storage.</param>
    /// <param name="destination">Caller-owned byte storage for the complete output window.</param>
    /// <param name="frames">Frames to interleave from each channel.</param>
    /// <param name="channels">The admitted mono or stereo channel count.</param>
    /// <param name="channelStride">Distance between channel windows in samples.</param>
    private static void InterleaveWindow(ReadOnlySpan<short> samples, Span<byte> destination,
        int frames, int channels, int channelStride)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = (frame * channels + channel) * sizeof(short);
                BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(offset, sizeof(short)),
                    samples[channel * channelStride + frame]);
            }
        }
    }

    /// <summary>Fills a bounded header buffer, observing cancellation between partial reads.</summary>
    /// <param name="input">The borrowed source at the requested header offset.</param>
    /// <param name="destination">The header bytes to fill.</param>
    /// <param name="token">Cancels reads.</param>
    /// <exception cref="EndOfStreamException">The source ends before the header is complete.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    private static void ReadHeaderBytes(Stream input, Span<byte> destination, CancellationToken token)
    {
        while (!destination.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var read = input.Read(destination);
            if (read == 0)
            {
                throw new EndOfStreamException("STRM header ended before its declared metadata.");
            }

            destination = destination[read..];
        }

        token.ThrowIfCancellationRequested();
    }

    /// <summary>Decodes the stream to interleaved PCM16 frames.</summary>
    public short[] Decode()
    {
        var result = new short[(long)SampleCount * Channels <= int.MaxValue
            ? SampleCount * Channels
            : throw new InvalidDataException("STRM is too long to decode into a single buffer.")];

        var scratch = new short[Math.Max(SamplesPerBlock, LastBlockSamples)];
        var position = DataOffset;
        var frame = 0;

        for (var block = 0; block < BlockCount; block++)
        {
            var last = block == BlockCount - 1;
            var length = last ? LastBlockLength : BlockLength;
            var samples = last ? LastBlockSamples : SamplesPerBlock;

            for (var channel = 0; channel < Channels; channel++)
            {
                var available = Math.Max(0, Math.Min(length, _data.Length - position));
                var span = _data.AsSpan(position, available);
                var decoded = DecodeBlock(span, scratch.AsSpan(0, samples));

                for (var i = 0; i < samples; i++)
                {
                    var at = (frame + i) * Channels + channel;
                    if (at < result.Length)
                    {
                        result[at] = i < decoded ? scratch[i] : (short)0;
                    }
                }

                position += length;
            }

            frame += samples;
        }

        return result;
    }

    private int DecodeBlock(ReadOnlySpan<byte> block, Span<short> destination)
    {
        if (WaveType == NitroWaveType.Adpcm)
        {
            return NitroAdpcm.Decode(block, destination);
        }

        var decoded = SwavFile.DecodeWave(WaveType, block);
        var n = Math.Min(decoded.Length, destination.Length);
        decoded.AsSpan(0, n).CopyTo(destination);
        return n;
    }
}
