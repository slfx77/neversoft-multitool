using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts standalone VAG audio files and headerless SPU-ADPCM streams to WAV.
///     Handles two variants:
///     1. Standard VAG with "VAGp" header (sample rate + data size from header)
///     2. Headerless raw SPU-ADPCM blocks (defaults to specified sample rate)
///     Used for PS2 .vag files and extensionless voice/music streams from STREAMS WADs.
/// </summary>
public static class VagDecoder
{
    private const uint VagpMagic = 0x56414770; // "VAGp" big-endian
    private const int VagHeaderSize = 48;
    private const int DefaultSampleRate = 22050;

    /// <summary>
    ///     Converts a VAG or raw SPU-ADPCM file to a WAV file.
    ///     Returns an AudioConvertResult indicating success/failure.
    /// </summary>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir, int overrideSampleRate = 0)
    {
        try
        {
            return ConvertToWav(
                File.ReadAllBytes(inputPath),
                Path.GetFileNameWithoutExtension(inputPath),
                outputDir,
                overrideSampleRate);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>In-memory variant of <see cref="ConvertToWav(string, string, int)" />.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir,
        int overrideSampleRate = 0)
    {
        try
        {
            if (KvagAudio.HasMagic(data))
            {
                return KvagAudio.ConvertToWav(data, stem, outputDir, overrideSampleRate);
            }

            if (data.Length < SpuAdpcm.BlockSize)
            {
                return new AudioConvertResult { ErrorMessage = "File too small to contain audio data" };
            }

            int sampleRate;
            ReadOnlySpan<byte> adpcmData;

            if (TryParseVagHeader(data, out var header))
            {
                if (!HasCompleteVagPayload(data.Length, header.DataSize))
                {
                    return new AudioConvertResult
                    {
                        ErrorMessage =
                            $"VAG payload is truncated: header declares {header.DataSize} bytes, but only {data.Length - VagHeaderSize} bytes are available."
                    };
                }

                sampleRate = overrideSampleRate > 0 ? overrideSampleRate : header.SampleRate;
                adpcmData = data.AsSpan(VagHeaderSize, header.DataSize);
            }
            else if (SpuStereoMusicStream.IsStereoMusic(data))
            {
                // Neversoft PS2 music stream: chunk-interleaved stereo at 48 kHz
                // (see SpuStereoMusicStream for the engine-source derivation).
                var stereoPcm = SpuStereoMusicStream.DecodeInterleaved(data);
                if (stereoPcm.Length == 0)
                {
                    return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
                }

                var stereoRate = overrideSampleRate > 0 ? overrideSampleRate : SpuStereoMusicStream.SampleRate;
                var stereoWavPath = Path.Combine(outputDir, $"{stem}.wav");
                WavWriter.WritePcm16(stereoWavPath, stereoRate, 2, stereoPcm);

                return new AudioConvertResult { Success = true, SamplesWritten = 1 };
            }
            else
            {
                // Headerless raw SPU-ADPCM (voice streams — mono at STREAM_PITCH 22050 Hz)
                sampleRate = overrideSampleRate > 0 ? overrideSampleRate : DefaultSampleRate;
                adpcmData = data.AsSpan();
            }

            var pcm = SpuAdpcm.Decode(adpcmData);
            if (pcm.Length == 0)
            {
                return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
            }

            var wavPath = Path.Combine(outputDir, $"{stem}.wav");
            WavWriter.WritePcm16(wavPath, sampleRate, 1, pcm);

            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>In-memory variant of <see cref="Probe(string)" />.</summary>
    public static VagProbeResult? Probe(byte[] data)
    {
        try
        {
            if (KvagAudio.HasMagic(data))
            {
                return KvagAudio.Probe(data) is { } kvag
                    ? new VagProbeResult(kvag.SampleRate, kvag.DurationSeconds, true, null, kvag.Channels)
                    : null;
            }

            if (data.Length < SpuAdpcm.BlockSize)
            {
                return null;
            }

            if (TryParseVagHeader(data, out var header))
            {
                if (!HasCompleteVagPayload(data.Length, header.DataSize))
                {
                    return null;
                }

                var totalSamples = SpuAdpcm.CountDecodedSamples(
                    data.AsSpan(VagHeaderSize, header.DataSize));
                return new VagProbeResult(
                    header.SampleRate,
                    totalSamples / (double)header.SampleRate,
                    true,
                    header.Name);
            }

            if (SpuStereoMusicStream.IsStereoMusic(data))
            {
                return new VagProbeResult(
                    SpuStereoMusicStream.SampleRate,
                    SpuStereoMusicStream.EstimateDuration(data.Length),
                    false,
                    null,
                    2);
            }

            var samples = SpuAdpcm.CountDecodedSamples(data);
            var duration = samples / (double)DefaultSampleRate;
            return new VagProbeResult(DefaultSampleRate, duration, false, null);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Probes a file to determine if it's a valid VAG/SPU-ADPCM audio file.
    ///     Returns the sample rate and estimated duration, or null if not audio.
    /// </summary>
    public static VagProbeResult? Probe(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            if (stream.Length < 4)
            {
                return null;
            }

            var headerBytes = new byte[Math.Min(VagHeaderSize, stream.Length)];
            stream.ReadExactly(headerBytes);

            if (KvagAudio.HasMagic(headerBytes))
            {
                return Probe(File.ReadAllBytes(filePath));
            }

            if (stream.Length < SpuAdpcm.BlockSize)
            {
                return null;
            }

            if (TryParseVagHeader(headerBytes, out var header))
            {
                if (!HasCompleteVagPayload(stream.Length, header.DataSize))
                {
                    return null;
                }

                var totalSamples = CountDecodedSamples(
                    stream,
                    VagHeaderSize,
                    header.DataSize);
                return new VagProbeResult(
                    header.SampleRate,
                    totalSamples / (double)header.SampleRate,
                    true,
                    header.Name);
            }

            // Headerless music streams are chunk-interleaved stereo — detection
            // needs a bounded prefix (only files big enough to hold 2 L/R chunk
            // pairs pay this read; voice streams skip it on size alone).
            if (stream.Length >= SpuStereoMusicStream.ChunkSize * 4)
            {
                var prefixLength = (int)Math.Min(stream.Length, SpuStereoMusicStream.ChunkSize * 2L * 24);
                var prefix = new byte[prefixLength];
                stream.Position = 0;
                stream.ReadExactly(prefix);

                if (SpuStereoMusicStream.IsStereoMusic(prefix))
                {
                    return new VagProbeResult(
                        SpuStereoMusicStream.SampleRate,
                        SpuStereoMusicStream.EstimateDuration(stream.Length),
                        false,
                        null,
                        2);
                }
            }

            // Headerless mono: scan only the 2-byte block headers so authored
            // padding after the end marker does not inflate the timeline.
            var samples = CountDecodedSamples(stream, 0, stream.Length);
            var duration = samples / (double)DefaultSampleRate;
            return new VagProbeResult(DefaultSampleRate, duration, false, null);
        }
        catch
        {
            return null;
        }
    }

    private static bool HasCompleteVagPayload(long fileLength, int dataSize)
    {
        return fileLength >= VagHeaderSize && dataSize <= fileLength - VagHeaderSize;
    }

    private static long CountDecodedSamples(Stream stream, long offset, long byteCount)
    {
        stream.Position = offset;
        return SpuAdpcm.CountDecodedSamples(stream, byteCount);
    }

    private static bool TryParseVagHeader(ReadOnlySpan<byte> data, out VagHeader header)
    {
        header = default;
        if (data.Length < VagHeaderSize)
        {
            return false;
        }

        // "VAGp" is stored big-endian in the file
        var magic = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (magic != VagpMagic)
        {
            return false;
        }

        var version = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
        var dataSize = BinaryPrimitives.ReadInt32BigEndian(data[12..]);
        var sampleRate = BinaryPrimitives.ReadInt32BigEndian(data[16..]);

        // Sanity check
        if (sampleRate <= 0 || sampleRate > 96000 || dataSize <= 0)
        {
            return false;
        }

        // Name is at offset 32, 16 bytes, null-terminated ASCII
        var nameSpan = data.Slice(32, 16);
        var nameEnd = nameSpan.IndexOf((byte)0);
        var name = nameEnd > 0
            ? Encoding.ASCII.GetString(nameSpan[..nameEnd])
            : Encoding.ASCII.GetString(nameSpan).TrimEnd('\0');

        header = new VagHeader(version, dataSize, sampleRate, name.Length > 0 ? name : null);
        return true;
    }

    private readonly record struct VagHeader(int Version, int DataSize, int SampleRate, string? Name);

    public sealed record VagProbeResult(
        int SampleRate,
        double DurationSeconds,
        bool HasHeader,
        string? Name,
        int Channels = 1);
}
