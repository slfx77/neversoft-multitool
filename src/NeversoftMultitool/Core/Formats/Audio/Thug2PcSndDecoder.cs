using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts THUG2 PC <c>.snd</c> sound effects to 16-bit mono PCM WAV.
/// </summary>
/// <remarks>
///     These files are RIFF/WAVE containers whose <c>fmt </c> chunk falsely claims
///     PCM. <c>nAvgBytesPerSec</c> instead stores the decoded byte count: four times
///     the compressed payload length, or two bytes less for an odd sample count.
/// </remarks>
public static class Thug2PcSndDecoder
{
    /// <summary>Converts a completely captured physical SND without allocating its complete encoded payload.</summary>
    /// <param name="inputPath">The input fully read and closed before original decoder admission and WAV creation.</param>
    /// <param name="outputDir">The existing direct-overwrite destination, including same-input/output paths.</param>
    /// <returns>The existing codec/output error result or one successfully written WAV.</returns>
    /// <remarks>Uses Shared's bounded temporary snapshot to preserve full-read admission and input closure before
    /// output. Temporary disk and hashing grow with encoded input; pending input/snapshot retirement propagates
    /// through existing diagnostics instead of being discarded. Output overwrite and partial-file behavior remain.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
        => PhysicalWaveConversion.Execute(inputPath, input => ConvertPreparedToWav(input,
            Path.GetFileNameWithoutExtension(inputPath), outputDir));

    /// <summary>Converts supplied SND bytes through the existing bounded decoder without a complete PCM array.</summary>
    /// <param name="data">Borrowed complete encoded bytes, left unchanged and never replaced by an original source.</param>
    /// <param name="stem">The output basename without directory components.</param>
    /// <param name="outputDir">The destination whose missing parents are created after input and PCM-size admission.</param>
    /// <returns>The existing error result, or success counting one completed mono WAV as one sample.</returns>
    /// <remarks>Retains direct overwrite/truncation and partial output on an output failure. The supplied array and
    /// public array-returning decoder remain compatible; only encoded/sample/output scratch is bounded here.
    /// This synchronous compatibility overload adds no cancellation or source ownership.</remarks>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            if (!IsOutputStem(stem))
            {
                return new AudioConvertResult
                {
                    ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
                };
            }

            if (!TryDescribe(data, out var info, out var sampleCount, out var error))
            {
                return new AudioConvertResult { ErrorMessage = error };
            }

            if (sampleCount == 0)
            {
                return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
            }

            using var input = new MemoryStream(data, writable: false);
            return WriteDirectWave(input, info, sampleCount, stem, outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Applies the unchanged SND admission policy to a completely captured physical input.</summary>
    /// <param name="input">The completed zero-based snapshot, borrowed after its original input has closed.</param>
    /// <param name="stem">The original physical basename.</param><param name="outputDir">The existing WAV destination.</param>
    /// <returns>The same first admission error or direct conversion result as the byte overload.</returns>
    private static AudioConvertResult ConvertPreparedToWav(Stream input, string stem, string outputDir)
    {
        if (!IsOutputStem(stem))
        {
            return new AudioConvertResult
            {
                ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
            };
        }
        if (!TryDescribe(input, out var info, out var sampleCount, out var error, CancellationToken.None))
        {
            return new AudioConvertResult { ErrorMessage = error };
        }
        if (sampleCount == 0)
        {
            return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
        }
        return WriteDirectWave(input, info, sampleCount, stem, outputDir);
    }

    /// <summary>Writes the byte and physical compatibility routes with their original direct output policy.</summary>
    /// <param name="input">The fully admitted encoded cursor, borrowed and left open.</param>
    /// <param name="info">The existing SND format and actual-clamped data range.</param>
    /// <param name="sampleCount">The original decoded count, including its odd-nibble rule.</param>
    /// <param name="stem">The validated original output basename.</param><param name="outputDir">The existing destination.</param>
    /// <returns>Success counting one completed mono WAV as one sample.</returns>
    /// <remarks>PCM-size admission precedes directory creation and truncation. Output failures may leave the same
    /// direct partial WAV; callers retain their existing ordinary ErrorMessage normalization.</remarks>
    private static AudioConvertResult WriteDirectWave(Stream input, in RiffWaveInfo info, int sampleCount,
        string stem, string outputDir)
    {
        ValidateOutputSampleCount(sampleCount);
        var destination = Path.Combine(outputDir, $"{stem}.wav");
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var output = File.Create(destination);
        WriteDecodedSamples(input, info, sampleCount, output, CancellationToken.None);
        return new AudioConvertResult { Success = true, SamplesWritten = 1 };
    }

    /// <summary>Converts one original SND occurrence through bounded stateful windows and an owned WAV transaction.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains owned by the caller.</param>
    /// <param name="stem">The planned basename without directory components.</param>
    /// <param name="outputDir">The destination whose prior output remains until complete publication.</param>
    /// <param name="cancellationToken">Cancels preparation, metadata, bounded decoding and publication.</param>
    /// <returns>The existing codec/output result, counting one completed WAV as one sample.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled with its original token.</exception>
    /// <exception cref="IOException">Original source access or retained input/output retirement fails.</exception>
    /// <remarks>Forward-only inputs require the existing bounded snapshot because SND admission compares the declared
    /// decoded RIFF extent against the complete actual input. Encoded, sample and output windows are at most 64 KiB.
    /// Shared owns stage-writer closure and failed retirement; the application retains its codec and transaction policy.</remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOutputStem(stem))
                {
                    return new AudioConvertResult
                    {
                        ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
                    };
                }
                if (!TryDescribe(input, out var info, out var sampleCount, out var error, cancellationToken))
                {
                    return new AudioConvertResult { ErrorMessage = error };
                }
                ValidateOutputSampleCount(sampleCount);
                var destination = Path.Combine(outputDir, $"{stem}.wav");
                TransactionalOutputFile.WriteTransactionallyOwned(destination, [source.FileSystemPath], stage =>
                    MediaOutputFileWriter.Write(stage,
                        output => WriteDecodedSamples(input, info, sampleCount, output, cancellationToken),
                        "Thug2PcSndDecoder.OutputCleanupFailure", cancellationToken), ".wav", cancellationToken);
                return new AudioConvertResult { Success = true, SamplesWritten = 1 };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (!AudioProcessRetirement.HasRetirement(failure))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new AudioConvertResult { ErrorMessage = failure.Message };
            }
        }, cancellationToken);
    }

    /// <summary>Preserves the existing PCM writer's sample-byte cap before a source conversion creates its stage.</summary>
    /// <param name="samples">The admitted nonnegative mono sample count.</param>
    /// <exception cref="ArgumentException">Decoded PCM16 exceeds the original runtime byte-array limit.</exception>
    private static void ValidateOutputSampleCount(int samples)
    {
        var dataSize = (long)samples * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Writes the Shared WAV header and exact stateful SND samples without complete encoded or decoded arrays.</summary>
    /// <param name="input">The borrowed seekable source cursor retained by AudioSourceInput.</param>
    /// <param name="info">The existing admitted RIFF format and actual-clamped data range.</param>
    /// <param name="sampleCount">The exact decoded count, including the original final odd-nibble rule.</param>
    /// <param name="output">The Shared-owned stage writer, left open by this callback.</param>
    /// <param name="cancellationToken">Checked around each bounded read, decode and write.</param>
    /// <exception cref="IOException">Original source or stage access fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static void WriteDecodedSamples(Stream input, in RiffWaveInfo info, int sampleCount, Stream output,
        CancellationToken cancellationToken)
    {
        const int maximumPcmBytes = 64 * 1024;
        var windowSamples = Math.Min(sampleCount, maximumPcmBytes / sizeof(short));
        var encoded = new byte[(windowSamples + 1) / 2];
        var samples = new short[windowSamples];
        var pcmBytes = new byte[windowSamples * sizeof(short)];
        WavWriter.WritePcm16Header(output, info.SampleRate, 1, sampleCount);
        input.Position = info.DataOffset;
        var remaining = sampleCount;
        var predictor = 0;
        var stepIndex = 0;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(remaining, samples.Length);
            var encodedBytes = (count + 1) / 2;
            input.ReadExactly(encoded.AsSpan(0, encodedBytes));
            cancellationToken.ThrowIfCancellationRequested();
            Thug2PcSndCodec.DecodeInto(encoded.AsSpan(0, encodedBytes), samples.AsSpan(0, count),
                ref predictor, ref stepIndex);
            for (var sample = 0; sample < count; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, count * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            remaining -= count;
        }
    }

    private static bool IsOutputStem(string? stem)
    {
        return !string.IsNullOrWhiteSpace(stem)
               && stem is not "." and not ".."
               && !Path.IsPathRooted(stem)
               && !stem.Contains('/')
               && !stem.Contains('\\');
    }

    /// <summary>Probes a physical SND input through bounded headers while retaining its complete-length discriminator.</summary>
    /// <param name="filePath">The original physical input, opened and closed by this metadata call.</param>
    /// <returns>The existing mono rate and decoded duration, or null for invalid SND, I/O or access-denied failures.</returns>
    public static Thug2PcSndProbeResult? Probe(string filePath)
    {
        try
        {
            using var input = File.OpenRead(filePath);
            return TryDescribe(input, out var info, out var sampleCount, out _, default)
                ? CreateProbeResult(info, sampleCount)
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static Thug2PcSndProbeResult? Probe(byte[] data)
    {
        if (!TryDescribe(data, out var info, out var sampleCount, out _))
        {
            return null;
        }

        return CreateProbeResult(info, sampleCount);
    }

    /// <summary>Reads SND metadata from the original occurrence using the same full-extent RIFF discriminator.</summary>
    /// <param name="source">The borrowed asset whose source and archive leases remain retained by its caller.</param>
    /// <param name="cancellationToken">Cancels opening, necessary forward-input preparation and bounded metadata reads.</param>
    /// <returns>The same admitted mono rate and declared decoded duration as the byte probe, otherwise null.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access, extent representation or owned-cursor retirement fails.</exception>
    /// <remarks>Seekable sources read only RIFF headers. Forward-only sources use the existing bounded snapshot to
    /// establish their actual complete length; neither metadata path allocates an input-sized array.</remarks>
    internal static Thug2PcSndProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
            TryDescribe(input, out var info, out var sampleCount, out _, cancellationToken)
                ? CreateProbeResult(info, sampleCount)
                : null, cancellationToken);
    }

    /// <summary>Projects the unchanged SND rate and sample-count interpretation into existing probe fields.</summary>
    /// <param name="info">The admitted mono SND format.</param>
    /// <param name="sampleCount">The original exact decoded sample count.</param>
    /// <returns>The existing rate, mono channel count and duration.</returns>
    private static Thug2PcSndProbeResult CreateProbeResult(in RiffWaveInfo info, int sampleCount) =>
        new(info.SampleRate, 1, sampleCount / (double)info.SampleRate);

    /// <summary>Reads the original byte metadata and delegates its existing ordered SND admission policy.</summary>
    /// <param name="data">The borrowed complete input, including its ignored trailing chunks.</param>
    /// <param name="info">The existing RIFF format and actual-clamped data range.</param>
    /// <param name="sampleCount">The exact admitted decoded count.</param>
    /// <param name="error">The unchanged first layout or SND admission diagnostic.</param>
    /// <returns>True for the existing packed mono SND envelope.</returns>
    private static bool TryDescribe(
        ReadOnlySpan<byte> data,
        out RiffWaveInfo info,
        out int sampleCount,
        out string error)
    {
        sampleCount = 0;
        if (!RiffWaveReader.TryRead(data, out info))
        {
            error = "Not a RIFF/WAVE container with readable fmt and data chunks";
            return false;
        }

        var declaredFileLength = (long)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) + 8;
        return Describe(info, declaredFileLength, data.Length, out sampleCount, out error);
    }

    /// <summary>Reads bounded RIFF metadata and compares its decoded declaration against the full prepared source extent.</summary>
    /// <param name="input">The borrowed readable, seekable cursor with a zero-based remaining extent.</param>
    /// <param name="info">The original format fields and clamped data extent.</param>
    /// <param name="sampleCount">The unchanged admitted decoded count.</param>
    /// <param name="error">The first existing admission diagnostic.</param>
    /// <param name="cancellationToken">Checked around every bounded header access.</param>
    /// <returns>True for the same SND interpretation as the span entry point.</returns>
    /// <exception cref="IOException">Source access or full input representation fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static bool TryDescribe(Stream input, out RiffWaveInfo info, out int sampleCount, out string error,
        CancellationToken cancellationToken)
    {
        sampleCount = 0;
        if (!RiffWaveReader.TryRead(input, out info, cancellationToken))
        {
            error = "Not a RIFF/WAVE container with readable fmt and data chunks";
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = 4;
        Span<byte> riffSize = stackalloc byte[sizeof(uint)];
        input.ReadExactly(riffSize);
        cancellationToken.ThrowIfCancellationRequested();
        var declaredFileLength = (long)BinaryPrimitives.ReadUInt32LittleEndian(riffSize) + 8;
        return Describe(info, declaredFileLength, input.Length, out sampleCount, out error);
    }

    /// <summary>Applies one ordered SND admission policy to the byte, path and source metadata and conversion routes.</summary>
    /// <param name="info">The existing RIFF fields and actual-clamped data extent.</param>
    /// <param name="declaredFileLength">The RIFF declaration plus its eight-byte file prefix.</param>
    /// <param name="actualFileLength">The complete actual input length, including ignored trailing chunks.</param>
    /// <param name="sampleCount">The original decoded count after admission.</param>
    /// <param name="error">The unchanged first admission failure.</param>
    /// <returns>True only for the existing THUG2 mono packed-SND geometry and decoded-size relation.</returns>
    private static bool Describe(in RiffWaveInfo info, long declaredFileLength, long actualFileLength,
        out int sampleCount, out string error)
    {
        sampleCount = 0;
        // The authoring pipeline left the RIFF length describing the decoded
        // stream even though data contains the much smaller packed stream. This
        // is also the discriminator that keeps an ordinary 0.25-second PCM WAV
        // (whose byte rate can algebraically equal 4 * data length) from being
        // mistaken for THUG2 SND and decoded into static.
        if (declaredFileLength <= actualFileLength)
        {
            error = "Not a THUG2 PC SND payload: RIFF length does not describe a larger decoded stream";
            return false;
        }

        if (info.FormatTag != 1)
        {
            error = $"Unexpected wFormatTag 0x{info.FormatTag:X4} (expected the THUG2 PC PCM marker 0x0001)";
            return false;
        }

        if (info.Channels != 1)
        {
            error = $"Unsupported channel count {info.Channels} (THUG2 PC SND is mono)";
            return false;
        }

        if (info.BlockAlign != 2 || info.BitsPerSample != 16)
        {
            error =
                $"Unexpected PCM marker geometry: block align {info.BlockAlign}, {info.BitsPerSample} bits per sample";
            return false;
        }

        if (info.SampleRate <= 0)
        {
            error = $"Invalid sample rate {info.SampleRate}";
            return false;
        }

        if (info.DataLength <= 0)
        {
            error = "No compressed audio payload";
            return false;
        }

        var fullDecodedBytes = (long)info.DataLength * 4;
        if (info.AvgBytesPerSec != fullDecodedBytes && info.AvgBytesPerSec != fullDecodedBytes - 2)
        {
            error =
                $"Not a THUG2 PC SND payload: decoded byte count {info.AvgBytesPerSec} does not match " +
                $"compressed length {info.DataLength}";
            return false;
        }

        if ((info.AvgBytesPerSec & 1) != 0)
        {
            error = $"Invalid decoded byte count {info.AvgBytesPerSec}";
            return false;
        }

        sampleCount = info.AvgBytesPerSec >> 1;
        error = "";
        return true;
    }
}
