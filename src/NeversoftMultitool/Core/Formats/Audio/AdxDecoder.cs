using System.Text;
using NeversoftMultitool.Core.BinaryIO;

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
        try
        {
            using var stream = File.OpenRead(inputPath);
            return ConvertStreamToWav(stream, Path.GetFileNameWithoutExtension(inputPath), outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>In-memory variant of <see cref="ConvertToWav(string, string)" />.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ConvertStreamToWav(stream, stem, outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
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
    /// <remarks>Source errors propagate outside codec normalization. The decoded PCM array is unchanged.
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
            result = ConvertPreparedToWav(snapshot.Stream, stem, outputDir, cancellationToken);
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
    /// <param name="cancellationToken">Cancels header, frame and interleaving work before output begins.</param>
    /// <returns>The unchanged codec or output result.</returns>
    /// <exception cref="OperationCanceledException">The original job token cancels decoding.</exception>
    internal static AudioConvertResult ConvertPreparedToWav(Stream stream, string stem, string outputDir,
        CancellationToken cancellationToken)
    {
        try
        {
            return ConvertStreamToWav(stream, stem, outputDir, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Validates ADX encoding, decodes declared frames and writes the existing PCM16 WAV result.</summary>
    /// <param name="stream">The caller-owned seekable encoded input.</param>
    /// <param name="stem">The preplanned output basename.</param>
    /// <param name="outputDir">The existing output destination.</param>
    /// <param name="cancellationToken">Cancels supported decoding boundaries before WAV writing begins.</param>
    /// <returns>The unchanged validation error or successful one-sample output result.</returns>
    /// <exception cref="OperationCanceledException">The source job is canceled.</exception>
    /// <exception cref="IOException">Encoded input access or WAV publication fails.</exception>
    private static AudioConvertResult ConvertStreamToWav(Stream stream, string stem, string outputDir,
        CancellationToken cancellationToken = default)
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

        var (coef1, coef2) = CalculateCoefficients(header.HighpassFrequency, header.SampleRate);

        stream.Position = header.DataOffset;

        var samples = DecodeFrames(reader, header, framesPerChannel, coef1, coef2, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var outputPath = Path.Combine(outputDir, stem + ".wav");
        WavWriter.WritePcm16(outputPath, header.SampleRate, header.ChannelCount, samples);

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

    /// <summary>Decodes original interleaved ADX blocks using independent channel histories.</summary>
    /// <param name="reader">The borrowed reader positioned at the first frame.</param>
    /// <param name="header">The validated stream and sample layout.</param>
    /// <param name="framesPerChannel">The declared number of blocks for each channel.</param>
    /// <param name="coef1">The original first prediction coefficient.</param>
    /// <param name="coef2">The original second prediction coefficient.</param>
    /// <param name="cancellationToken">Cancels between frame blocks and before interleaving.</param>
    /// <returns>The original interleaved PCM16 sample array.</returns>
    /// <exception cref="OperationCanceledException">The job is canceled before decoding completes.</exception>
    private static short[] DecodeFrames(BinaryReader reader, AdxHeader header, long framesPerChannel,
        int coef1, int coef2, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var totalInterleavedFrames = framesPerChannel * header.ChannelCount;

        // Per-channel history
        var hist1 = new int[header.ChannelCount];
        var hist2 = new int[header.ChannelCount];

        // Decode interleaved frames into per-channel buffers
        var channelBuffers = new List<short>[header.ChannelCount];
        for (var ch = 0; ch < header.ChannelCount; ch++)
        {
            channelBuffers[ch] = new List<short>(header.TotalSamples);
        }

        long framesDecoded = 0;
        while (framesDecoded < totalInterleavedFrames &&
               reader.BaseStream.Position + header.BlockSize <= reader.BaseStream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ch = (int)(framesDecoded % header.ChannelCount);

            var scale = ReadBigEndianInt16(reader) + 1;
            var dataBytes = reader.ReadBytes(header.BlockSize - 2);

            foreach (var b in dataBytes)
            {
                // High nibble first, then low nibble
                var highNibble = (b >> 4) & 0x0F;
                var lowNibble = b & 0x0F;

                DecodeNibble(highNibble, scale, coef1, coef2, ref hist1[ch], ref hist2[ch], channelBuffers[ch]);
                DecodeNibble(lowNibble, scale, coef1, coef2, ref hist1[ch], ref hist2[ch], channelBuffers[ch]);
            }

            framesDecoded++;
        }

        // Interleave channels into output
        return InterleaveChannels(channelBuffers, header.TotalSamples, header.ChannelCount, cancellationToken);
    }

    private static void DecodeNibble(int nibble, int scale, int coef1, int coef2,
        ref int hist1, ref int hist2, List<short> output)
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
        output.Add((short)sample);
    }

    /// <summary>Interleaves complete channel samples up to the original declared per-channel count.</summary>
    /// <param name="channelBuffers">Decoded original channel lists.</param>
    /// <param name="totalSamples">The declared per-channel sample count.</param>
    /// <param name="channelCount">The original channel count.</param>
    /// <param name="cancellationToken">Cancels before allocation and between sample groups.</param>
    /// <returns>The unchanged PCM16 channel ordering without zero-filling incomplete groups.</returns>
    /// <exception cref="OperationCanceledException">The job is canceled before interleaving completes.</exception>
    private static short[] InterleaveChannels(List<short>[] channelBuffers, int totalSamples, int channelCount,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var samplesPerChannel = Math.Min(totalSamples,
            channelBuffers.Min(b => b.Count));

        var output = new short[samplesPerChannel * channelCount];
        for (var i = 0; i < samplesPerChannel; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var ch = 0; ch < channelCount; ch++)
            {
                output[i * channelCount + ch] = channelBuffers[ch][i];
            }
        }

        return output;
    }

    private static ushort ReadBigEndianUInt16(BinaryReader reader)
    {
        var b = reader.ReadBytes(2);
        return (ushort)((b[0] << 8) | b[1]);
    }

    private static short ReadBigEndianInt16(BinaryReader reader)
    {
        var b = reader.ReadBytes(2);
        return (short)((b[0] << 8) | b[1]);
    }

    private static uint ReadBigEndianUInt32(BinaryReader reader)
    {
        var b = reader.ReadBytes(4);
        return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);
    }

    private sealed class AdxHeader
    {
        public byte Encoding { get; init; }
        public byte BlockSize { get; init; }
        public byte BitsPerSample { get; init; }
        public byte ChannelCount { get; init; }
        public int SampleRate { get; init; }
        public int TotalSamples { get; init; }
        public int HighpassFrequency { get; init; }
        public int DataOffset { get; init; }
    }

    public sealed record AdxProbeResult(
        int SampleRate,
        int Channels,
        int TotalSamples,
        double DurationSeconds);
}
