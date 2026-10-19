using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Zodiac's KVAG carrier and SSI IMA ADPCM, distinct from Sony VAGp/SPU.</summary>
public static class KvagAudio
{
    private static readonly int[] IndexDelta = [-1, -1, -1, -1, 2, 4, 6, 8];

    private static readonly int[] Steps =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230,
        253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327,
        3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
        11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    ];

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("KVAG"u8);
    }

    public static Info? Probe(ReadOnlySpan<byte> data)
    {
        return ProbeHeader(data, data.Length);
    }

    /// <summary>Applies the original KVAG metadata rules to a header and its completely read input extent.</summary>
    /// <param name="header">At least the first 14 input bytes; no encoded audio is required.</param>
    /// <param name="inputLength">The complete input length, after its source-read boundary has succeeded.</param>
    /// <returns>The original metadata when the declared payload exactly matches the complete extent; otherwise null.</returns>
    /// <remarks>Callers must establish the complete readable extent first. This helper neither opens nor owns an input.</remarks>
    internal static Info? ProbeHeader(ReadOnlySpan<byte> header, long inputLength)
    {
        if (inputLength <= 14 || header.Length < 14 || !HasMagic(header))
        {
            return null;
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var rate = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        var stereo = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        if (size != inputLength - 14 || size > 64 * 1024 * 1024 || rate is < 1 or > 384000 || stereo > 1)
        {
            return null;
        }

        return new Info(rate, stereo + 1, (int)size);
    }

    public static short[] Decode(ReadOnlySpan<byte> data)
    {
        var info = Probe(data) ?? throw new InvalidDataException("Invalid or truncated KVAG audio.");
        var samples = new short[checked(info.EncodedBytes * 2)];
        Span<int> predictors = stackalloc int[2];
        Span<int> indices = stackalloc int[2];
        predictors.Clear();
        indices.Clear();
        DecodeWindow(data[14..], info.Channels, samples, predictors, indices);
        return samples;
    }

    /// <summary>Decodes complete encoded bytes using the same high-first nibble math and retained channel state.</summary>
    /// <param name="encoded">The borrowed complete-byte window, without its carrier header.</param>
    /// <param name="channels">One shared predictor or two independent stereo predictors.</param>
    /// <param name="samples">The destination for exactly twice the encoded-byte count.</param>
    /// <param name="predictors">The two retained predictor values, initially zero for a new stream.</param>
    /// <param name="indices">The two retained step indices, initially zero for a new stream.</param>
    private static void DecodeWindow(ReadOnlySpan<byte> encoded, int channels, Span<short> samples,
        Span<int> predictors, Span<int> indices)
    {
        for (var i = 0; i < encoded.Length * 2; i++)
        {
            // High nibble first; stereo assigns the low nibble to a separate
            // channel state. Mono advances one state for both nibbles.
            var nibble = (i & 1) == 0 ? encoded[i / 2] >> 4 : encoded[i / 2] & 15;
            var channel = i % channels;
            var step = Steps[indices[channel]];
            var delta = step >> 3;
            if ((nibble & 1) != 0)
            {
                delta += step >> 2;
            }

            if ((nibble & 2) != 0)
            {
                delta += step >> 1;
            }

            if ((nibble & 4) != 0)
            {
                delta += step;
            }

            predictors[channel] = Math.Clamp(predictors[channel] + ((nibble & 8) != 0 ? -delta : delta),
                short.MinValue, short.MaxValue);
            indices[channel] = Math.Clamp(indices[channel] + IndexDelta[nibble & 7], 0, 88);
            samples[i] = (short)predictors[channel];
        }
    }

    /// <summary>Converts an original KVAG occurrence through bounded encoded and PCM windows.</summary>
    /// <param name="source">The borrowed asset retained by its caller until any failed input retirement completes.</param>
    /// <param name="stem">The existing planned output stem.</param>
    /// <param name="outputDirectory">The caller's original destination.</param>
    /// <param name="sampleRateOverride">A positive effective output rate, or zero to keep the authored rate.</param>
    /// <param name="cancellationToken">The original preparation, decode and publication lifetime.</param>
    /// <returns>The existing success count or ordinary carrier/output failure result.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels conversion.</exception>
    /// <exception cref="IOException">Actual original source access or retained output/input retirement fails.</exception>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDirectory,
        int sampleRateOverride = 0, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input => ConvertPreparedInputToWav(input, source.FileSystemPath,
            stem, outputDirectory, sampleRateOverride, cancellationToken), cancellationToken);
    }

    /// <summary>Converts an already prepared KVAG cursor without reopening or retiring its borrowed source.</summary>
    /// <param name="input">The original normalized readable and seekable cursor, retained by the existing source adapter.</param>
    /// <param name="protectedSourcePath">The original physical source when available, used only by the output alias guard.</param>
    /// <param name="stem">The unchanged output stem validated by the existing mobile output policy.</param>
    /// <param name="outputDirectory">The original output destination.</param>
    /// <param name="sampleRateOverride">A positive output-rate override, or zero to use the authored rate.</param>
    /// <param name="cancellationToken">The existing preparation, decoding and output lifetime.</param>
    /// <returns>One published WAV or the unchanged ordinary invalid-carrier/output diagnostic.</returns>
    /// <exception cref="OperationCanceledException">Cancellation propagates with the original token.</exception>
    /// <exception cref="IOException">Marked writer/stage retirement fails and retains its ordered prerequisites.</exception>
    /// <remarks>Actual source failures remain observed by the enclosing AudioSourceInput owner. This helper owns no
    /// cursor or source lease; Shared retires the output writer before the transaction's exact stage and original inputs.</remarks>
    internal static AudioConvertResult ConvertPreparedInputToWav(Stream input, string? protectedSourcePath,
        string stem, string outputDirectory, int sampleRateOverride = 0, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = ProbePreparedInput(input, cancellationToken)
                ?? throw new InvalidDataException("Invalid or truncated KVAG audio.");
            var path = MobileAudioFormatSupport.PrepareOutputPath(stem, outputDirectory);
            var sampleRate = sampleRateOverride > 0 ? sampleRateOverride : info.SampleRate;
            TransactionalOutputFile.WriteTransactionallyOwned(path, [protectedSourcePath], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    WavWriter.WritePcm16Header(output, sampleRate, info.Channels, info.SampleFrames);
                    WriteDecodedPayload(input, output, info, cancellationToken);
                }, "KvagAudio.OutputCleanupFailure", cancellationToken), ".wav", cancellationToken);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                                      && !AudioProcessRetirement.HasRetirement(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Reads the existing KVAG metadata from one owned original cursor without an encoded payload array.</summary>
    /// <param name="source">The borrowed asset whose source and lease remain owned by its caller.</param>
    /// <param name="cancellationToken">Cancels preparation and bounded metadata access.</param>
    /// <returns>The same exact header/complete-extent metadata, or null for an unsupported carrier.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Actual original source or cursor retirement fails.</exception>
    internal static Info? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input => ProbePreparedInput(input, cancellationToken), cancellationToken);
    }

    /// <summary>Applies the original fourteen-byte carrier gate to the complete normalized cursor extent.</summary>
    /// <param name="input">The borrowed readable, seekable cursor whose extent belongs to this original occurrence.</param>
    /// <param name="cancellationToken">Checked around the header read.</param>
    /// <returns>The unchanged exact-length, rate and channel admission result.</returns>
    /// <exception cref="ArgumentException">The input cannot read and seek.</exception>
    /// <exception cref="IOException">An admitted-size header cannot be read from the original input.</exception>
    private static Info? ProbePreparedInput(Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("KVAG requires a readable seekable input.", nameof(input));
        }
        var length = input.Length;
        if (length <= 14 || length > 14L + 64 * 1024 * 1024)
        {
            return null;
        }
        Span<byte> header = stackalloc byte[14];
        input.Position = 0;
        input.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();
        return ProbeHeader(header, length);
    }

    /// <summary>Writes the original SSI IMA sample sequence in bounded complete-byte windows with persistent channel state.</summary>
    /// <param name="input">The borrowed complete KVAG input.</param>
    /// <param name="output">The caller-owned WAV payload writer.</param>
    /// <param name="info">The admitted authored channel and encoded-byte extent.</param>
    /// <param name="cancellationToken">Checked around each bounded read, decode and output write.</param>
    /// <exception cref="IOException">Original input or output access fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static void WriteDecodedPayload(Stream input, Stream output, Info info, CancellationToken cancellationToken)
    {
        var window = Math.Min(info.EncodedBytes, 16 * 1024);
        var encoded = new byte[window];
        var samples = new short[window * 2];
        var pcmBytes = new byte[window * 2 * sizeof(short)];
        Span<int> predictors = stackalloc int[2];
        Span<int> indices = stackalloc int[2];
        predictors.Clear();
        indices.Clear();
        input.Position = 14;
        var remaining = info.EncodedBytes;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(remaining, encoded.Length);
            input.ReadExactly(encoded.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            DecodeWindow(encoded.AsSpan(0, count), info.Channels, samples, predictors, indices);
            for (var sample = 0; sample < count * 2; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, count * 2 * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            remaining -= count;
        }
    }

    /// <summary>Converts prepared KVAG bytes through the same bounded PCM writer as original-source conversion.</summary>
    /// <param name="data">The caller's encoded storage, borrowed without copying or modification.</param>
    /// <param name="stem">The existing validated output stem.</param>
    /// <param name="outputDirectory">The caller's original output destination.</param>
    /// <param name="sampleRateOverride">A positive output rate, or a nonpositive value to retain the authored rate.</param>
    /// <returns>One published WAV or the existing invalid-carrier/output diagnostic.</returns>
    /// <remarks>The compatibility decoder remains available separately; conversion no longer allocates a complete
    /// PCM array. Failed transactional cleanup retains its owner through the existing prepared-input contract.</remarks>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDirectory,
        int sampleRateOverride = 0)
    {
        return ConvertToWav(data, stem, outputDirectory, sampleRateOverride, CancellationToken.None);
    }

    /// <summary>Converts prepared bytes with the admitted operation's cancellation and ordered cleanup lifetime.</summary>
    /// <param name="data">The original encoded array, borrowed without copying or modification.</param>
    /// <param name="stem">The existing validated output stem.</param>
    /// <param name="outputDirectory">The original output destination.</param>
    /// <param name="sampleRateOverride">A positive effective rate or the authored-rate default.</param>
    /// <param name="cancellationToken">Cancels preparation, bounded decoding and transactional publication.</param>
    /// <returns>The same one-WAV conversion result or ordinary invalid-input/output diagnostic.</returns>
    /// <exception cref="OperationCanceledException">The admitted operation is canceled.</exception>
    /// <exception cref="Exception">Marked output cleanup remains pending; its retry owner retains the borrowed input.</exception>
    internal static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDirectory,
        int sampleRateOverride, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Preserve the original invalid-carrier result, including a null array, before preparing any output.
        if (Probe(data) is null)
        {
            return new AudioConvertResult { ErrorMessage = "Invalid or truncated KVAG audio." };
        }
        var input = new MemoryStream(data, writable: false);
        var retained = false;
        try
        {
            return ConvertPreparedInputToWav(input, null, stem, outputDirectory, sampleRateOverride, cancellationToken);
        }
        catch (Exception failure) when (AudioProcessRetirement.HasRetirement(failure))
        {
            retained = AudioProcessRetirement.RetainPrerequisite(failure, new ExploreArchiveOwner(input));
            throw;
        }
        finally
        {
            if (!retained)
            {
                input.Dispose();
            }
        }
    }

    public sealed record Info(int SampleRate, int Channels, int EncodedBytes)
    {
        public long SampleFrames => EncodedBytes * 2L / Channels;
        public double DurationSeconds => SampleFrames / (double)SampleRate;
    }
}
