using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;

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
            return ProbeSeekableInput(stream, (_, _) => Probe(File.ReadAllBytes(filePath)), default);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Probes the VAG branch of the existing extensionless-file admission gate without a payload array.</summary>
    /// <param name="source">The original borrowed source; its asset or archive owner remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels preparation, bounded complete-input reads and metadata reads.</param>
    /// <returns>Unchanged VAG, raw SPU, stereo or KVAG metadata when the complete input has a positive 16-byte-aligned
    /// extent within the original Array.MaxLength limit; otherwise null.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels opening, preparation or a bounded read.</exception>
    /// <exception cref="IOException">Source access, an extent beyond the original Array.MaxLength limit, temporary storage or
    /// owned-cursor retirement fails.</exception>
    /// <remarks>
    /// This is the VAG branch only: callers retain their preceding Wii DSP probe and existing I/O rejection policy.
    /// One source cursor is owned by AudioSourceInput; forward-only sources use its existing Shared snapshot.
    /// Every admitted-size input is read completely before its alignment or codec is classified, including bytes
    /// after the first SPU end marker. The later metadata reads reuse that cursor and the existing codec helpers.
    /// Memory is bounded by a 64 KiB drain buffer and the existing 24-pair stereo detection prefix and its
    /// existing detector arrays. No input-sized encoded payload or PCM materialization is added. Original source
    /// failures and independent cleanup diagnostics propagate.
    /// Cancellation during bounded reads is an intentional improvement over the original synchronous full read.
    /// </remarks>
    public static VagProbeResult? ProbeHeaderlessSource(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream =>
        {
            // Seekable sources already carry the caller token in the adapter's Shared range.
            // Only its forward-only snapshot needs a token-bound borrowed range during metadata reads.
            if (stream is BorrowedReadOnlyRangeStream)
            {
                return ProbeHeaderlessInput(stream, cancellationToken);
            }

            using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length, cancellationToken);
            return ProbeHeaderlessInput(input, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Preserves the complete-read boundary before the original extensionless VAG admission rules.</summary>
    /// <param name="input">The prepared cursor whose bounded reads carry the original caller token.</param>
    /// <param name="cancellationToken">Cancels the complete read and existing metadata operation.</param>
    /// <returns>Unchanged codec metadata for the original positive, aligned, array-bounded candidate extent.</returns>
    /// <exception cref="IOException">The source exceeds the original Array.MaxLength byte-array admission limit.</exception>
    private static VagProbeResult? ProbeHeaderlessInput(Stream input, CancellationToken cancellationToken)
    {
        var length = input.Length;
        if (length > Array.MaxLength)
        {
            throw new IOException("The audio input exceeds the original Array.MaxLength byte-array admission limit.");
        }

        DrainCompleteInput(input, cancellationToken);
        if (length <= 0 || length % SpuAdpcm.BlockSize != 0)
        {
            return null;
        }

        // Keep codec-only normalization inside the callback, after the complete source-read boundary.
        // Input/storage I/O and cancellation remain failures; AudioSourceInput additionally restores any
        // observed original source exception even when a codec-only failure was normalized here.
        try
        {
            input.Position = 0;
            return ProbeSeekableInput(input, static (header, extent) =>
                KvagAudio.ProbeHeader(header, extent) is { } kvag
                    ? new VagProbeResult(kvag.SampleRate, kvag.DurationSeconds, true, null, kvag.Channels)
                    : null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not IOException and not UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Consumes the complete retained extent before any codec or alignment result can be returned.</summary>
    /// <param name="stream">The same independently owned operation cursor, initially at zero.</param>
    /// <param name="cancellationToken">Checked before and after each bounded read, including completion.</param>
    private static void DrainCompleteInput(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        var remaining = stream.Length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, buffer.Length);
            var read = stream.Read(buffer.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                throw new EndOfStreamException("The audio input ended before its retained extent was completely read.");
            }

            remaining -= read;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Runs the existing VAG, stereo and SPU metadata rules over one prepared seekable cursor.</summary>
    /// <param name="stream">The borrowed cursor positioned at zero.</param>
    /// <param name="probeKvag">The original file compatibility probe or the bounded complete-extent KVAG probe.</param>
    /// <param name="cancellationToken">Checked around bounded prefix reads; source admission also carries it in its range.</param>
    /// <returns>Unchanged codec metadata, or null for a malformed declared payload.</returns>
    private static VagProbeResult? ProbeSeekableInput(Stream stream,
        Func<byte[], long, VagProbeResult?> probeKvag, CancellationToken cancellationToken)
    {
        if (stream.Length < 4)
        {
            return null;
        }

        var headerBytes = new byte[Math.Min(VagHeaderSize, stream.Length)];
        ReadProbePrefix(stream, headerBytes, cancellationToken);
        if (KvagAudio.HasMagic(headerBytes))
        {
            return probeKvag(headerBytes, stream.Length);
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

            var totalSamples = CountDecodedSamples(stream, VagHeaderSize, header.DataSize);
            return new VagProbeResult(header.SampleRate, totalSamples / (double)header.SampleRate, true, header.Name);
        }

        // The same first 24 complete L/R pairs are sufficient for the existing stereo detector.
        if (stream.Length >= SpuStereoMusicStream.ChunkSize * 4)
        {
            var prefixLength = (int)Math.Min(stream.Length, SpuStereoMusicStream.ChunkSize * 2L * 24);
            var prefix = new byte[prefixLength];
            stream.Position = 0;
            ReadProbePrefix(stream, prefix, cancellationToken);
            if (SpuStereoMusicStream.IsStereoMusic(prefix))
            {
                return new VagProbeResult(SpuStereoMusicStream.SampleRate,
                    SpuStereoMusicStream.EstimateDuration(stream.Length), false, null, 2);
            }
        }

        var samples = CountDecodedSamples(stream, 0, stream.Length);
        return new VagProbeResult(DefaultSampleRate, samples / (double)DefaultSampleRate, false, null);
    }

    /// <summary>Reads the existing bounded header or stereo prefix with cancellation between bounded chunks.</summary>
    /// <param name="stream">The same borrowed metadata cursor.</param>
    /// <param name="destination">The header or at most 24 stereo pairs.</param>
    /// <param name="cancellationToken">Checked before and after each at most 64 KiB read.</param>
    private static void ReadProbePrefix(Stream stream, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(destination.Length, 64 * 1024);
            stream.ReadExactly(destination[..count]);
            cancellationToken.ThrowIfCancellationRequested();
            destination = destination[count..];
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

        header = new VagHeader(dataSize, sampleRate, name.Length > 0 ? name : null);
        return true;
    }

    private readonly record struct VagHeader(int DataSize, int SampleRate, string? Name);

    public sealed record VagProbeResult(
        int SampleRate,
        double DurationSeconds,
        bool HasHeader,
        string? Name,
        int Channels = 1);
}
