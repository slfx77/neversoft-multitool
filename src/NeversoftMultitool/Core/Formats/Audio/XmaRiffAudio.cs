using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Canonical RIFF wrapper and decoder bridge for Neversoft's raw Xbox 360
///     XMA packet streams. Both measured container families use 2 KiB packets
///     and the same ffmpeg-compatible 0x0166 wrapper.
/// </summary>
internal static class XmaRiffAudio
{
    public const int PacketSize = 2048;
    public const int BlockSize = 0x8000;
    public const int WaveHeaderSize = 80;

    private const ushort WaveFormatXma = 0x0166;
    private const byte EncoderVersion = 4;

    internal static void WriteWaveHeader(
        Span<byte> header,
        int channels,
        int sampleRate,
        int dataSize,
        int decodedSampleCount)
    {
        if (header.Length < WaveHeaderSize)
        {
            throw new ArgumentException("XMA header buffer is too small", nameof(header));
        }

        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        if (sampleRate is < 4000 or > 192000)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        if (dataSize <= 0 || decodedSampleCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                dataSize <= 0 ? nameof(dataSize) : nameof(decodedSampleCount));
        }

        var blockCount = checked((dataSize + BlockSize - 1) / BlockSize);
        if (blockCount > ushort.MaxValue)
        {
            throw new InvalidDataException("XMA stream has too many 32 KiB blocks");
        }

        header[..WaveHeaderSize].Clear();
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], checked((uint)(dataSize + 72)));
        "WAVEfmt "u8.CopyTo(header[8..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 52);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..22], WaveFormatXma);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..24], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(
            header[28..32], checked((uint)(sampleRate * channels * sizeof(short))));
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..34], sizeof(short));
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..36], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[36..38], 34);
        BinaryPrimitives.WriteUInt16LittleEndian(header[38..40], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[44..48], (uint)decodedSampleCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[48..52], BlockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[56..60], (uint)decodedSampleCount);
        header[69] = EncoderVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(header[70..72], (ushort)blockCount);
        "data"u8.CopyTo(header[72..76]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[76..80], (uint)dataSize);
    }

    internal static bool RunFfmpeg(
        string inputPath, string outputPath, out string error, CancellationToken cancellationToken = default)
    {
        return StrictFfmpegAudioConverter.RunFfmpeg(inputPath, outputPath, out error, cancellationToken);
    }

    internal static bool IsPcm16WaveFile(
        string path, int sampleRate, int channels, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // This gate validates newly produced decoder output before publication,
        // not authored game files. RiffWaveReader intentionally tolerates wrong
        // RIFF lengths, truncated data and damaged trailing chunks in that corpus;
        // using it here could replace a good destination with a partial decode.
        if (sampleRate <= 0 || channels <= 0 || channels > ushort.MaxValue / sizeof(short))
        {
            return false;
        }

        var blockAlign = channels * sizeof(short);
        var byteRate = (long)sampleRate * blockAlign;
        if (byteRate > uint.MaxValue)
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 12)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[12];
            stream.ReadExactly(header);
            if (!header[..4].SequenceEqual("RIFF"u8)
                || !header[8..].SequenceEqual("WAVE"u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8L != stream.Length)
            {
                return false;
            }

            var haveFormat = false;
            var haveData = false;
            Span<byte> chunk = stackalloc byte[8];
            Span<byte> format = stackalloc byte[18];
            while (stream.Position < stream.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stream.Length - stream.Position < chunk.Length)
                {
                    return false;
                }

                stream.ReadExactly(chunk);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
                var paddedSize = (long)size + (size & 1u);
                if (paddedSize > stream.Length - stream.Position)
                {
                    return false;
                }

                var next = stream.Position + paddedSize;

                if (chunk[..4].SequenceEqual("fmt "u8))
                {
                    if (haveFormat || size < 16 || size == 17)
                    {
                        return false;
                    }

                    stream.ReadExactly(format[..(size == 16 ? 16 : 18)]);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1
                        || BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) != channels
                        || BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) != sampleRate
                        || BinaryPrimitives.ReadUInt32LittleEndian(format[8..]) != byteRate
                        || BinaryPrimitives.ReadUInt16LittleEndian(format[12..]) != blockAlign
                        || BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) != 16
                        || (size >= 18 && BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) != size - 18))
                    {
                        return false;
                    }

                    haveFormat = true;
                }
                else if (chunk[..4].SequenceEqual("data"u8))
                {
                    if (!haveFormat || haveData || size == 0 || size % blockAlign != 0)
                    {
                        return false;
                    }

                    haveData = true;
                }

                // Normal LIST/JUNK/fact/smpl and other extra chunks are allowed,
                // including after data, but their complete padded extents must fit.
                stream.Position = next;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return haveFormat && haveData;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
