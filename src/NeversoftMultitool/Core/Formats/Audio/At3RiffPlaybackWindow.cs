using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The source-proven eight-byte ATRAC3+ fact window, in per-channel PCM
///     frames. Other codecs do not inherit this delay rule. See
///     docs/formats/psp-at3-audio.md for the pinned firmware/decoder sources.
/// </summary>
internal sealed record At3RiffPlaybackWindow(
    int SampleRate,
    int Channels,
    int EncodedBlockAlignment,
    long EncodedSampleCapacity,
    uint FactSampleCount,
    uint FactFirstSampleOffset,
    Pcm16WavLoop? Loop)
{
    internal const int SamplesPerEncodedBlock = 2048;
    internal const int DecoderDelay = 0x170;

    // E923AABF-CB58-4471-A119-FFFA01E4CE62, serialized as a WAVE GUID.
    private static readonly byte[] Atrac3PlusGuid =
        [0xBF, 0xAA, 0x23, 0xE9, 0x58, 0xCB, 0x71, 0x44, 0xA1, 0x19, 0xFF, 0xFA, 0x01, 0xE4, 0xCE, 0x62];

    internal long FirstValidSample => (long)FactFirstSampleOffset + DecoderDelay;

    /// <summary>
    ///     Returns null for another codec; recognized ATRAC3+ with an unproved
    ///     or malformed layout throws instead of silently losing its window.
    ///     Only bounded chunk prefixes are read, never the compressed payload.
    /// </summary>
    internal static At3RiffPlaybackWindow? Read(Stream input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("A readable, seekable AT3 stream is required", nameof(input));
        }

        input.Position = 0;
        if (input.Length < 12)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[12];
        input.ReadExactly(header);
        if (!At3Decoder.IsAt3(header))
        {
            return null;
        }

        var problem = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8L == input.Length
            ? null
            : "RIFF size does not match the complete input";
        var recognized = false;
        var formatCount = 0;
        var factCount = 0;
        var dataCount = 0;
        var samplerCount = 0;
        byte[]? format = null;
        byte[]? sampler = null;
        uint sampleCount = 0, firstOffset = 0, dataSize = 0;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> prefix = stackalloc byte[60];
        while (input.Position < input.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (input.Length - input.Position < chunk.Length)
            {
                problem ??= "incomplete chunk header";
                break;
            }

            input.ReadExactly(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var available = input.Length - input.Position;
            var next = input.Position + size + (size & 1u);
            var isFormat = chunk[..4].SequenceEqual("fmt "u8);
            var isFact = chunk[..4].SequenceEqual("fact"u8);
            var isSampler = chunk[..4].SequenceEqual("smpl"u8);
            var prefixLength = isFormat || isFact || isSampler
                ? (int)Math.Min(Math.Min(size, available), prefix.Length)
                : 0;
            input.ReadExactly(prefix[..prefixLength]);

            if (isFormat)
            {
                formatCount++;
                recognized |= prefixLength >= 40
                              && BinaryPrimitives.ReadUInt16LittleEndian(prefix) == 0xFFFE
                              && prefix.Slice(24, 16).SequenceEqual(Atrac3PlusGuid);
                format = prefix[..prefixLength].ToArray();
                if (size != 52 || dataCount != 0)
                {
                    problem ??= "expected one complete 52-byte fmt before data";
                }
            }
            else if (isFact)
            {
                factCount++;
                if (size != 8 || prefixLength != 8 || dataCount != 0)
                {
                    problem ??= "expected one complete eight-byte fact before data";
                }
                else
                {
                    sampleCount = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
                    firstOffset = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
                }
            }
            else if (isSampler)
            {
                samplerCount++;
                // Only the single forward-loop descriptor is established by
                // this corpus. Its sampler-data size is retained as opaque:
                // SND0 authors 24 despite having no bytes beyond the loop.
                if (size != 60 || prefixLength != 60)
                {
                    problem ??= "unsupported or incomplete sampler chunk";
                }
                else
                {
                    sampler = prefix.ToArray();
                }
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                dataCount++;
                dataSize = size;
                if (formatCount != 1 || factCount != 1)
                {
                    problem ??= "data must follow the unique fmt and fact chunks";
                }

                if (next != input.Length)
                {
                    problem ??= "the encoded data chunk must be terminal";
                }
            }

            if (next > input.Length)
            {
                problem ??= "chunk payload or padding extends past the input";
                break;
            }

            input.Position = next;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!recognized)
        {
            return null;
        }

        if (problem != null)
        {
            throw Invalid(problem);
        }

        if (formatCount != 1 || factCount != 1 || dataCount != 1 || samplerCount > 1
            || format is not { Length: 52 })
        {
            throw Invalid("fmt, fact and data must be unique and complete");
        }

        var formatSpan = format.AsSpan();
        if (BinaryPrimitives.ReadUInt16LittleEndian(formatSpan[16..]) != 34
            || BinaryPrimitives.ReadUInt16LittleEndian(formatSpan[18..]) != SamplesPerEncodedBlock)
        {
            throw Invalid("unproved fmt extension or encoded sample-block size");
        }

        var rate = BinaryPrimitives.ReadUInt32LittleEndian(formatSpan[4..]);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(formatSpan[2..]);
        var blockAlignment = BinaryPrimitives.ReadUInt16LittleEndian(formatSpan[12..]);
        if (rate == 0 || rate > int.MaxValue || channels == 0
            || blockAlignment == 0 || dataSize == 0 || dataSize % blockAlignment != 0
            || sampleCount == 0 || firstOffset == 0)
        {
            throw Invalid("invalid authored rate, channels, blocks, or positive fact window");
        }

        var capacity = (long)(dataSize / blockAlignment) * SamplesPerEncodedBlock;
        var firstValid = (long)firstOffset + DecoderDelay;
        var endPadding = capacity - firstValid - sampleCount;
        if (endPadding < 0 || endPadding >= SamplesPerEncodedBlock)
        {
            throw Invalid("authored window must leave only the final block's padding");
        }

        Pcm16WavLoop? loop = null;
        if (sampler != null)
        {
            var raw = sampler.AsSpan();
            var rawStart = BinaryPrimitives.ReadUInt32LittleEndian(raw[44..]);
            var rawEnd = BinaryPrimitives.ReadUInt32LittleEndian(raw[48..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(raw[28..]) != 1
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[36..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[40..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[52..]) != 0
                || rawStart < firstOffset || rawEnd < rawStart
                || (long)rawEnd - firstOffset >= sampleCount)
            {
                throw Invalid("unproved forward loop or loop outside the authored window");
            }

            // Runtime adds DecoderDelay to raw loop positions, so it cancels
            // against the output origin. Do NOT subtract FirstValidSample.
            loop = new Pcm16WavLoop(rawStart - firstOffset, rawEnd - firstOffset,
                BinaryPrimitives.ReadUInt32LittleEndian(raw[56..]));
        }

        var pcmBlockAlignment = (long)channels * sizeof(short);
        var outputBytes = sampleCount * pcmBlockAlignment;
        if (pcmBlockAlignment > ushort.MaxValue || rate * pcmBlockAlignment > uint.MaxValue
                                                || capacity * pcmBlockAlignment + 36 > uint.MaxValue
                                                || outputBytes + 36 + (loop == null ? 0 : 68) > uint.MaxValue)
        {
            throw Invalid("decoded PCM cannot be represented by a RIFF PCM16 WAV");
        }

        return new At3RiffPlaybackWindow((int)rate, channels, blockAlignment,
            capacity, sampleCount, firstOffset, loop);
    }

    internal AudioPcmTranscoder WrapTranscoder(AudioPcmTranscoder transcoder)
    {
        ArgumentNullException.ThrowIfNull(transcoder);
        return (input, output, out error, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var success = transcoder(input, output, out error, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!success)
            {
                return false;
            }

            if (!XmaRiffAudio.IsPcm16WaveFile(output, SampleRate, Channels, cancellationToken))
            {
                error = "ATRAC3+ decoder did not produce a complete authored-layout PCM16 WAV";
                return false;
            }

            using (var raw = File.OpenRead(output))
            {
                var (_, length) = FindPcmData(raw, cancellationToken);
                if (length / (Channels * sizeof(short)) != EncodedSampleCapacity)
                {
                    error = "ATRAC3+ decoder PCM frame count does not match the full encoded capacity";
                    return false;
                }
            }

            TrimStagedWave(output, cancellationToken);
            error = "";
            return true;
        };
    }

    private void TrimStagedWave(string stagedPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmedPath = stagedPath + $".{Guid.NewGuid():N}.trim";
        try
        {
            using (var raw = File.OpenRead(stagedPath))
            using (var output = new FileStream(trimmedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(output))
            {
                var (dataOffset, _) = FindPcmData(raw, cancellationToken);
                var pcmBlockAlignment = Channels * sizeof(short);
                var dataBytes = checked((uint)(FactSampleCount * pcmBlockAlignment));
                writer.Write("RIFF"u8);
                writer.Write(checked(36u + dataBytes + (Loop == null ? 0u : 68u)));
                writer.Write("WAVEfmt "u8);
                writer.Write(16u);
                writer.Write((ushort)1);
                writer.Write((ushort)Channels);
                writer.Write((uint)SampleRate);
                writer.Write(checked((uint)((long)SampleRate * pcmBlockAlignment)));
                writer.Write((ushort)pcmBlockAlignment);
                writer.Write((ushort)16);
                writer.Write("data"u8);
                writer.Write(dataBytes);

                raw.Position = dataOffset + FirstValidSample * pcmBlockAlignment;
                var buffer = new byte[64 * 1024];
                long remaining = dataBytes;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(buffer.Length, remaining);
                    raw.ReadExactly(buffer.AsSpan(0, count));
                    writer.Write(buffer.AsSpan(0, count));
                    remaining -= count;
                }

                if (Loop is { } loop)
                {
                    WriteLoop(writer, loop);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(trimmedPath, stagedPath, true);
        }
        finally
        {
            try
            {
                if (File.Exists(trimmedPath))
                {
                    File.Delete(trimmedPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only the private intermediate can remain; publication has
                // not occurred and the shared bridge still cleans its stage.
            }
        }
    }

    private void WriteLoop(BinaryWriter writer, Pcm16WavLoop loop)
    {
        writer.Write("smpl"u8);
        writer.Write(60u);
        writer.Write(0u); // manufacturer
        writer.Write(0u); // product
        writer.Write(checked((uint)Math.Floor(1_000_000_000d / SampleRate + 0.5d)));
        writer.Write(60u); // MIDI unity note
        writer.Write(0u); // pitch fraction
        writer.Write(0u); // SMPTE format
        writer.Write(0u); // SMPTE offset
        writer.Write(1u); // loop count
        writer.Write(0u); // no extra sampler data
        writer.Write(0u); // cue-point ID
        writer.Write(0u); // forward loop
        writer.Write(loop.StartSampleFrame);
        writer.Write(loop.EndSampleFrameInclusive);
        writer.Write(0u); // fractional loop offset
        writer.Write(loop.PlayCount); // metadata, not inferred runtime repetitions
    }

    private static (long Offset, uint Length) FindPcmData(Stream stream, CancellationToken cancellationToken)
    {
        // Called only after strict complete-PCM validation, which already
        // establishes unique data and complete padded chunk boundaries.
        stream.Position = 12;
        Span<byte> header = stackalloc byte[8];
        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(header);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            if (header[..4].SequenceEqual("data"u8))
            {
                return (stream.Position, size);
            }

            stream.Position += (long)size + (size & 1u);
        }

        throw Invalid("validated decoder WAV lost its data chunk");
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Malformed ATRAC3+ playback window: {reason}");
    }
}
