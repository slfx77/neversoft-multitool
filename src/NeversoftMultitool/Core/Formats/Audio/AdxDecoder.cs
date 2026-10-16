using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Decodes CRI ADX ADPCM audio files to PCM WAV.
///     ADX is a lossy audio format used in many Dreamcast and PS2 games.
/// </summary>
public static class AdxDecoder
{
    private const int HeaderSize = 18;

    /// <summary>Reads validated ADX timeline metadata without decoding audio.</summary>
    /// <param name="data">The complete borrowed encoded input, never modified.</param>
    /// <returns>The original declared timeline, or null for invalid input or any existing byte-reader failure.</returns>
    public static AdxProbeResult? Probe(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            using var reader = new BinaryReader(stream, Encoding.ASCII, true);
            var header = ReadHeader(reader);
            return DescribeProbe(header, stream.Length);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads ADX metadata from one original source cursor without materializing a seekable encoded payload.</summary>
    /// <param name="source">The borrowed asset whose source lease remains retained by its caller.</param>
    /// <param name="cancellationToken">Cancels cursor admission, bounded header reads and any forward-input snapshot.</param>
    /// <returns>The same validated declared timeline as the byte probe, or null for an ordinary malformed header or extent.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled before or during source access.</exception>
    /// <exception cref="IOException">Original source access, the array-sized extent or owned-cursor retirement fails.</exception>
    /// <remarks>Seekable sources read only the 18-byte header and trust their captured remaining Length; unread payload
    /// bytes are not decoded or revalidated. Forward-only sources use AudioSourceInput's existing complete seekable
    /// snapshot, with bounded copy memory and O(input bytes) temporary disk before metadata validation. That existing
    /// helper establishes forward input length before the array-envelope check, so oversized forward input can also
    /// consume temporary storage before rejection. Prepared extents retain the former byte-array envelope.
    /// Known source failures and failed retirement remain observable,
    /// with existing retry owners preceding the caller-retained source; base OpenRead fallbacks may still allocate.</remarks>
    internal static AdxProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = input.Length;
            if (length > Array.MaxLength)
            {
                throw new IOException("ADX input exceeds the supported encoded byte-array extent.");
            }
            if (length < HeaderSize)
            {
                return null;
            }
            var bytes = new byte[HeaderSize];
            input.ReadExactly(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            using var headerInput = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(headerInput, Encoding.ASCII, leaveOpen: true);
            return DescribeProbe(ReadHeader(reader), length);
        }, cancellationToken);
    }

    /// <summary>Applies the unchanged ADX header and required-payload arithmetic to a captured complete extent.</summary>
    /// <param name="header">The original 18-byte parser result, or null for an unrecognized magic.</param>
    /// <param name="length">The byte input length or stable source cursor's captured remaining extent.</param>
    /// <returns>The same rate, channels, sample count and fractional duration, or null for ordinary codec rejection.</returns>
    private static AdxProbeResult? DescribeProbe(AdxHeader? header, long length)
    {
        if (header == null ||
            header.Encoding != 3 ||
            header.BitsPerSample != 4 ||
            header.BlockSize <= 2 ||
            header.ChannelCount == 0 ||
            header.SampleRate <= 0 ||
            header.TotalSamples <= 0 ||
            header.DataOffset < HeaderSize ||
            header.DataOffset > length)
        {
            return null;
        }

        var samplesPerFrame = (header.BlockSize - 2) * 2;
        var framesPerChannel = ((long)header.TotalSamples + samplesPerFrame - 1) / samplesPerFrame;
        var requiredPayloadBytes = framesPerChannel * header.ChannelCount * header.BlockSize;
        if (requiredPayloadBytes > length - header.DataOffset)
        {
            return null;
        }

        return new AdxProbeResult(
            header.SampleRate,
            header.ChannelCount,
            header.TotalSamples,
            header.TotalSamples / (double)header.SampleRate);
    }

    /// <summary>
    ///     Converts an ADX file to a WAV file in the specified output directory.
    /// </summary>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
    {
        return ConvertPhysicalToWav(inputPath, outputDir, CancellationToken.None);
    }

    /// <summary>In-memory variant of <see cref="ConvertToWav(string, string)" />.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        return ConvertToWav(data, stem, outputDir, null, CancellationToken.None);
    }

    /// <summary>Retains the prepared byte decoder boundary while protecting a known original path and forwarding its job token.</summary>
    /// <param name="data">The complete already prepared encoded payload.</param>
    /// <param name="stem">The original planned output basename.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="sourcePath">Optional known original file protected from output aliases.</param>
    /// <param name="cancellationToken">The operation's original decoding and publication token.</param>
    /// <returns>The existing codec/output result after bounded PCM production.</returns>
    /// <exception cref="OperationCanceledException">The original operation is canceled.</exception>
    /// <exception cref="Exception">Marked unfinished retirement is retained by the caller.</exception>
    internal static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir, string? sourcePath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ConvertStreamToWav(stream, stem, outputDir, sourcePath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Converts the original physical path through the bounded writer while retaining the physical dispatch boundary.</summary>
    /// <param name="inputPath">Original physical file whose basename and source-alias protection are retained.</param>
    /// <param name="outputDir">The existing planned output directory.</param>
    /// <param name="cancellationToken">Cancels opening, decoding and transactional publication.</param>
    /// <param name="openInput">Optional owned original cursor factory; ordinary calls use File.OpenRead.</param>
    /// <returns>The original one-sample success or normalized ordinary codec/output failure.</returns>
    /// <exception cref="OperationCanceledException">The original job token is canceled.</exception>
    /// <exception cref="Exception">Marked unfinished retirement remains observable to the owning caller.</exception>
    internal static AudioConvertResult ConvertPhysicalToWav(string inputPath, string outputDir,
        CancellationToken cancellationToken, Func<string, Stream>? openInput = null)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = openInput is null ? File.OpenRead(inputPath) : openInput(inputPath);
            return ConvertStreamToWav(stream, Path.GetFileNameWithoutExtension(inputPath), outputDir,
                inputPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Converts an unprepared source after its complete encoded input has been captured and closed.</summary>
    /// <param name="source">The borrowed asset and its caller-retained source lease.</param>
    /// <param name="stem">The already planned output basename.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels complete input preparation and ADX decoding.</param>
    /// <returns>The existing ADX result, with one written WAV counted as one sample.</returns>
    /// <exception cref="OperationCanceledException">Preparation or decoding is canceled.</exception>
    /// <exception cref="IOException">Original source access or owned-input retirement fails.</exception>
    /// <remarks>Source errors propagate outside codec normalization. PCM uses bounded block groups after original cursor retirement.
    /// Asset sources using the base OpenRead fallback still materialize their existing ReadBytes payload.</remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(source, cancellationToken);
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            result = ConvertPreparedToWav(snapshot.Stream, stem, outputDir, cancellationToken, source.FileSystemPath);
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            AudioSourceInput.RetireSnapshot(snapshot, failure, result);
        }
    }

    /// <summary>Runs the existing ADX parser over a borrowed prepared cursor without changing codec error results.</summary>
    /// <param name="stream">A completed seekable encoded input, retained by its caller.</param>
    /// <param name="stem">The already planned output basename.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels header, bounded block production and output publication.</param>
    /// <param name="sourcePath">Optional known original path protected from output aliases.</param>
    /// <returns>The unchanged codec or output result.</returns>
    /// <exception cref="OperationCanceledException">The original job token cancels decoding.</exception>
    internal static AudioConvertResult ConvertPreparedToWav(Stream stream, string stem, string outputDir,
        CancellationToken cancellationToken, string? sourcePath = null)
    {
        try
        {
            return ConvertStreamToWav(stream, stem, outputDir, sourcePath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Validates ADX encoding, decodes declared frames and writes the existing PCM16 WAV result.</summary>
    /// <param name="stream">The caller-owned seekable encoded input.</param>
    /// <param name="stem">The preplanned output basename.</param>
    /// <param name="outputDir">The existing output destination.</param>
    /// <param name="sourcePath">Optional known input file protected by the existing alias checks.</param>
    /// <param name="cancellationToken">Cancels bounded decoding and transactional publication.</param>
    /// <returns>The unchanged validation error or successful one-sample output result.</returns>
    /// <exception cref="OperationCanceledException">The source job is canceled.</exception>
    /// <exception cref="IOException">Encoded input access or WAV publication fails.</exception>
    private static AudioConvertResult ConvertStreamToWav(Stream stream, string stem, string outputDir,
        string? sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        var header = ReadHeader(reader);
        cancellationToken.ThrowIfCancellationRequested();
        if (header == null)
        {
            return new AudioConvertResult { ErrorMessage = "Invalid ADX header" };
        }

        if (header.Encoding != 3)
        {
            return new AudioConvertResult { ErrorMessage = $"Unsupported ADX encoding type: {header.Encoding}" };
        }

        if (header.BitsPerSample != 4)
        {
            return new AudioConvertResult
            {
                ErrorMessage = $"Unsupported ADX bits per sample: {header.BitsPerSample}"
            };
        }

        if (header.BlockSize <= 2)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid ADX block size: {header.BlockSize}" };
        }

        if (header.ChannelCount == 0)
        {
            return new AudioConvertResult { ErrorMessage = "Invalid ADX channel count: 0" };
        }

        if (header.SampleRate <= 0)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid ADX sample rate: {header.SampleRate}" };
        }

        if (header.TotalSamples <= 0)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid ADX total sample count: {header.TotalSamples}" };
        }

        if (header.DataOffset < HeaderSize || header.DataOffset > stream.Length)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid ADX data offset: {header.DataOffset}" };
        }

        var samplesPerFrame = (header.BlockSize - 2) * 2;
        var framesPerChannel = ((long)header.TotalSamples + samplesPerFrame - 1) / samplesPerFrame;
        var requiredPayloadBytes = framesPerChannel * header.ChannelCount * header.BlockSize;
        var availablePayloadBytes = stream.Length - header.DataOffset;

        if (requiredPayloadBytes > availablePayloadBytes)
        {
            return new AudioConvertResult
            {
                ErrorMessage =
                    $"ADX payload is truncated: header declares {header.TotalSamples} samples per channel " +
                    $"requiring {requiredPayloadBytes} bytes, but only {availablePayloadBytes} bytes are available."
            };
        }

        ValidatePcm16Output(header.SampleRate, header.ChannelCount, (long)header.TotalSamples * header.ChannelCount);
        var outputPath = Path.Combine(outputDir, stem + ".wav");
        TransactionalOutputFile.WriteTransactionallyOwned(outputPath, [sourcePath], stage =>
            MediaOutputFileWriter.Write(stage, output =>
            {
                WavWriter.WritePcm16Header(output, header.SampleRate, header.ChannelCount, header.TotalSamples);
                WritePcm16(stream, output, header, cancellationToken);
            }, "AdxDecoder.OutputCleanupFailure", cancellationToken), ".wav", cancellationToken);

        return new AudioConvertResult { Success = true, SamplesWritten = 1 };
    }

    private static AdxHeader? ReadHeader(BinaryReader reader)
    {
        var magic = ReadBigEndianUInt16(reader);
        if (magic != 0x8000)
        {
            return null;
        }

        var copyrightOffset = ReadBigEndianUInt16(reader);
        var encoding = reader.ReadByte();
        var blockSize = reader.ReadByte();
        var bitsPerSample = reader.ReadByte();
        var channelCount = reader.ReadByte();
        var sampleRate = (int)ReadBigEndianUInt32(reader);
        var totalSamples = (int)ReadBigEndianUInt32(reader);
        var highpassFrequency = ReadBigEndianUInt16(reader);

        // Data starts after the copyright offset + 4 (for magic + offset field)
        var dataOffset = copyrightOffset + 4;

        return new AdxHeader
        {
            Encoding = encoding,
            BlockSize = blockSize,
            BitsPerSample = bitsPerSample,
            ChannelCount = channelCount,
            SampleRate = sampleRate,
            TotalSamples = totalSamples,
            HighpassFrequency = highpassFrequency,
            DataOffset = dataOffset
        };
    }

    private static (int coef1, int coef2) CalculateCoefficients(int highpassFrequency, int sampleRate)
    {
        var z = Math.Cos(2.0 * Math.PI * highpassFrequency / sampleRate);
        var a = Math.Sqrt(2.0) - z;
        var b = Math.Sqrt(2.0) - 1.0;
        var c = (a - Math.Sqrt((a + b) * (a - b))) / b;

        var coef1 = (int)(c * 8192.0);
        var coef2 = (int)(c * c * -4096.0);
        return (coef1, coef2);
    }

    /// <summary>Writes one bounded ADX channel-block group at a time using the unchanged prediction math and channel histories.</summary>
    /// <param name="input">Borrowed complete seekable encoded input; the validated data offset selects its first block.</param>
    /// <param name="output">Borrowed writable destination receiving raw interleaved little-endian PCM16.</param>
    /// <param name="header">The original validated 18-byte header interpretation.</param>
    /// <param name="cancellationToken">Cancels between partial reads, channel blocks and bounded output writes.</param>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">The encoded source ends unexpectedly or either borrowed stream rejects I/O.</exception>
    /// <remarks>Encoded storage is at most 255 bytes, histories at most 255 entries per array and PCM at most 258060 bytes.
    /// Complete final blocks still update every predictor sample; only declared output samples are serialized.</remarks>
    internal static void WritePcm16(Stream input, Stream output, AdxHeader header, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePcm16Output(header.SampleRate, header.ChannelCount, (long)header.TotalSamples * header.ChannelCount);
        var samplesPerFrame = (header.BlockSize - 2) * 2;
        var framesPerChannel = ((long)header.TotalSamples + samplesPerFrame - 1) / samplesPerFrame;
        var (coef1, coef2) = CalculateCoefficients(header.HighpassFrequency, header.SampleRate);
        var encoded = new byte[header.BlockSize];
        var hist1 = new int[header.ChannelCount];
        var hist2 = new int[header.ChannelCount];
        var pcm = new byte[samplesPerFrame * header.ChannelCount * sizeof(short)];
        input.Position = header.DataOffset;

        for (var frame = 0L; frame < framesPerChannel; frame++)
        {
            var outputSamples = (int)Math.Min(samplesPerFrame, header.TotalSamples - frame * samplesPerFrame);
            for (var ch = 0; ch < header.ChannelCount; ch++)
            {
                ReadBlock(input, encoded, cancellationToken);
                var scale = BinaryPrimitives.ReadInt16BigEndian(encoded) + 1;
                var sampleAt = 0;
                for (var at = 2; at < encoded.Length; at++)
                {
                    var sample = DecodeNibble(encoded[at] >> 4, scale, coef1, coef2, ref hist1[ch], ref hist2[ch]);
                    WriteSample(pcm, sampleAt, header.ChannelCount, ch, outputSamples, sample);
                    sampleAt++;
                    sample = DecodeNibble(encoded[at] & 0x0F, scale, coef1, coef2, ref hist1[ch], ref hist2[ch]);
                    WriteSample(pcm, sampleAt, header.ChannelCount, ch, outputSamples, sample);
                    sampleAt++;
                }
            }

            var count = outputSamples * header.ChannelCount * sizeof(short);
            for (var at = 0; at < count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(64 * 1024, count - at);
                output.Write(pcm.AsSpan(at, length));
                cancellationToken.ThrowIfCancellationRequested();
                at += length;
            }
        }
    }

    /// <summary>Serializes one declared sample at its interleaved channel stride while leaving clipped predictor updates intact.</summary>
    /// <param name="pcm">The fixed current block-group PCM buffer.</param>
    /// <param name="sampleAt">Decoded sample ordinal within this channel block, including any clipped tail.</param>
    /// <param name="channels">Original independent channel count.</param>
    /// <param name="channel">Original channel ordinal in the current block group.</param>
    /// <param name="outputSamples">Declared samples remaining in this block group.</param>
    /// <param name="sample">Already decoded sample whose history has been updated.</param>
    private static void WriteSample(Span<byte> pcm, int sampleAt, int channels, int channel, int outputSamples, short sample)
    {
        if (sampleAt < outputSamples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(
                pcm.Slice((sampleAt * channels + channel) * sizeof(short), sizeof(short)), sample);
        }
    }

    /// <summary>Completes one original encoded block with bounded read requests and cancellation between short reads.</summary>
    /// <param name="input">Borrowed source at the next channel-block boundary.</param>
    /// <param name="block">At most 255 encoded bytes owned by this decode.</param>
    /// <param name="cancellationToken">The unchanged job token.</param>
    /// <exception cref="EndOfStreamException">A source whose extent passed preflight ends before its complete block.</exception>
    private static void ReadBlock(Stream input, Span<byte> block, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < block.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = input.Read(block[read..]);
            if (count == 0)
            {
                throw new EndOfStreamException("ADX payload ended before its declared block.");
            }
            read += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Preserves the legacy WAV format checks and runtime PCM byte cap without allocating a sample array.</summary>
    /// <param name="sampleRate">Validated positive original sample rate.</param>
    /// <param name="channels">Validated original byte-sized channel count.</param>
    /// <param name="samples">Declared interleaved sample count, preserving the original writer's parameter name.</param>
    private static void ValidatePcm16Output(int sampleRate, int channels, long samples)
    {
        var blockAlign = (long)channels * sizeof(short);
        var byteRate = sampleRate * blockAlign;
        if (byteRate > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate),
                $"Sample rate {sampleRate} with block alignment {blockAlign} produces byte rate {byteRate}, " +
                "which exceeds the WAV 32-bit field.");
        }
        var dataSize = samples * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Decodes one high-first signed nibble using the original integer prediction, history and signed-16 clamp.</summary>
    /// <param name="nibble">Four-bit code, sign-extended before scaling.</param>
    /// <param name="scale">Signed big-endian source scale plus one.</param>
    /// <param name="coef1">Unchanged first integer prediction coefficient.</param>
    /// <param name="coef2">Unchanged second integer prediction coefficient.</param>
    /// <param name="hist1">Previous decoded sample in this channel.</param>
    /// <param name="hist2">The preceding decoded sample in this channel.</param>
    /// <returns>The exact next signed PCM16 sample.</returns>
    private static short DecodeNibble(int nibble, int scale, int coef1, int coef2,
        ref int hist1, ref int hist2)
    {
        // Sign-extend 4-bit nibble
        if (nibble >= 8)
        {
            nibble -= 16;
        }

        var prediction = (coef1 * hist1 + coef2 * hist2) >> 12;
        var sample = prediction + nibble * scale;
        sample = Math.Clamp(sample, short.MinValue, short.MaxValue);

        hist2 = hist1;
        hist1 = sample;
        return (short)sample;
    }

    private static ushort ReadBigEndianUInt16(BinaryReader reader)
    {
        var b = reader.ReadBytes(2);
        return (ushort)((b[0] << 8) | b[1]);
    }

    private static uint ReadBigEndianUInt32(BinaryReader reader)
    {
        var b = reader.ReadBytes(4);
        return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);
    }

    public sealed record AdxProbeResult(
        int SampleRate,
        int Channels,
        int TotalSamples,
        double DurationSeconds);
}
