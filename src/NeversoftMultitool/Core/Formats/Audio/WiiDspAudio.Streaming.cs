using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

public static partial class WiiDspAudio
{
    private const int FramesPerBlock = 512;
    private const string InvalidStreamMessage = "Not a complete Nintendo DSP-ADPCM stream";

    /// <summary>Validates a physical DSP source with fixed-size reads and no whole-file buffer.</summary>
    public static WiiDspAudioProbeResult? Probe(string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var input = OpenInput(inputPath);
            return ProbeStream(input, cancellationToken);
        }
        catch (Exception ex) when (IsConversionFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>
    ///     Writes one authored pass from the input's current position through exact EOF.
    ///     Neither stream is closed. Cancellation is cooperative between bounded synchronous
    ///     reads/writes; it cannot interrupt an arbitrary stream's blocked I/O. On failure,
    ///     the caller-owned destination may contain a partial WAV. Use ConvertToWav for
    ///     transactional file publication. Loop repetition and native mixing are not applied.
    /// </summary>
    public static WiiDspAudioProbeResult WriteWave(
        Stream destination, Stream input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return WriteWaveCore(destination, input, cancellationToken);
        }
        catch (Exception ex) when (IsConversionFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private static WiiDspAudioProbeResult WriteWaveCore(
        Stream destination, Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(input);
        if (ReferenceEquals(destination, input))
        {
            throw new ArgumentException("DSP input and WAV destination must be different streams.");
        }

        if (!input.CanRead || !destination.CanWrite)
        {
            throw new ArgumentException("DSP input must be readable and WAV destination must be writable.");
        }

        var sourceLength = input.CanSeek ? input.Length - input.Position : (long?)null;
        Span<byte> rawHeader = stackalloc byte[HeaderSize];
        ReadExactlyCancellable(input, rawHeader, cancellationToken);
        if (!TryReadStreamHeader(rawHeader, sourceLength, out var header))
        {
            throw new InvalidDataException(InvalidStreamMessage);
        }

        if (header.SampleCount > (uint.MaxValue - 36L) / sizeof(short))
        {
            throw new InvalidDataException("DSP PCM exceeds the WAV RIFF size limit.");
        }

        WavWriter.WritePcm16Header(destination, header.SampleRate, 1, header.SampleCount);
        cancellationToken.ThrowIfCancellationRequested();
        ProcessFrames(input, destination, rawHeader, header, cancellationToken);
        return ToProbe(header);
    }

    /// <summary>Streams a physical source to a sibling staging file, then safely publishes the complete WAV.</summary>
    public static AudioConvertResult ConvertToWav(
        string inputPath, string outputStem, string outputDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var fullInputPath = Path.GetFullPath(inputPath);
            using var input = OpenInput(fullInputPath);
            return ConvertStreamToWav(input, null, outputStem, outputDirectory, [fullInputPath], cancellationToken);
        }
        catch (Exception ex) when (IsConversionFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    ///     Physical assets stream directly. Archive assets retain the existing synchronous
    ///     byte-materialization interface, with cancellation checks around that read and
    ///     protection for the known outer carrier and exact encoded entry copies.
    /// </summary>
    public static AudioConvertResult ConvertToWav(
        AssetSource source, string outputStem, string outputDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        if (source.FileSystemPath is { } path)
        {
            return ConvertToWav(path, outputStem, outputDirectory, cancellationToken);
        }

        try
        {
            var carrierPath = (source as ArchiveAssetSource)?.Backend.ArchivePath;
            var data = source.ReadBytes();
            cancellationToken.ThrowIfCancellationRequested();
            return ConvertBytesToWav(data, outputStem, outputDirectory, [carrierPath], cancellationToken);
        }
        catch (Exception ex) when (IsConversionFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    private static AudioConvertResult ConvertBytesToWav(
        byte[] data, string outputStem, string outputDirectory,
        IReadOnlyList<string?> protectedPaths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        using var input = new MemoryStream(data, false);
        return ConvertStreamToWav(input, data, outputStem, outputDirectory, protectedPaths, cancellationToken);
    }

    private static AudioConvertResult ConvertStreamToWav(
        Stream input, byte[]? sourceBytes, string outputStem, string outputDirectory,
        IReadOnlyList<string?> protectedPaths, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceStart = input.Position;
            if (ProbeStream(input, cancellationToken) == null)
            {
                return new AudioConvertResult { Skipped = true, ErrorMessage = InvalidStreamMessage };
            }

            input.Position = sourceStart;

            if (string.IsNullOrWhiteSpace(outputStem) || outputStem is "." or ".."
                                                      || outputStem.IndexOfAny([
                                                          '/', '\\', ':', '"', '<', '>', '|', '*', '?'
                                                      ]) >= 0
                                                      || outputStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return new AudioConvertResult { ErrorMessage = "Output stem must be a plain file-name stem." };
            }

            var outputPath = Path.GetFullPath(Path.Combine(outputDirectory, outputStem + ".wav"));
            RejectInputCopy(outputPath, sourceBytes, cancellationToken);
            TransactionalOutputFile.WriteTransactionally(outputPath, protectedPaths, stagedPath =>
            {
                using (var output = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    WriteWave(output, input, cancellationToken);
                }
                // The transaction pins the resolved parent before invoking us. Recheck
                // that actual publication entry, not a possibly retargeted directory link.
                var pinnedOutputPath = Path.Combine(Path.GetDirectoryName(stagedPath)!, Path.GetFileName(outputPath));
                RejectInputCopy(pinnedOutputPath, sourceBytes, cancellationToken);
            }, cancellationToken);
            // AudioConvertResult counts complete output WAV files, not PCM sample frames.
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (IsConversionFailure(ex))
        {
            // Cancellation remains cancellation even when a read or staging cleanup also fails.
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    private static WiiDspAudioProbeResult? ProbeStream(Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var sourceLength = input.CanSeek ? input.Length - input.Position : (long?)null;
            Span<byte> rawHeader = stackalloc byte[HeaderSize];
            ReadExactlyCancellable(input, rawHeader, cancellationToken);
            if (!TryReadStreamHeader(rawHeader, sourceLength, out var header))
            {
                return null;
            }

            ProcessFrames(input, null, rawHeader, header, cancellationToken);
            return ToProbe(header);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static void ProcessFrames(Stream input, Stream? destination, ReadOnlySpan<byte> rawHeader,
        DspHeader header, CancellationToken cancellationToken)
    {
        Span<byte> encoded = stackalloc byte[FramesPerBlock * FrameSize];
        Span<byte> pcm = stackalloc byte[FramesPerBlock * SamplesPerFrame * sizeof(short)];
        Span<short> frameSamples = stackalloc short[SamplesPerFrame];
        Span<short> coefficients = stackalloc short[16];
        for (var index = 0; index < coefficients.Length; index++)
        {
            coefficients[index] =
                BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(CoefficientOffset + index * 2, 2));
        }

        var history1 = (int)BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(InitialHistory1Offset, 2));
        var history2 = (int)BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(InitialHistory2Offset, 2));
        var remainingFrames = (header.SampleCount + 13L) / SamplesPerFrame;
        var remainingSamples = header.SampleCount;
        var firstFrame = true;
        while (remainingFrames > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frameCount = (int)Math.Min(remainingFrames, FramesPerBlock);
            ReadExactlyCancellable(input, encoded[..(frameCount * FrameSize)], cancellationToken);
            var pcmBytes = 0;
            for (var index = 0; index < frameCount; index++)
            {
                var frame = encoded.Slice(index * FrameSize, FrameSize);
                if (frame[0] >> 4 > 7 || (firstFrame && frame[0] != rawHeader[InitialPredictorScaleOffset + 1]))
                {
                    throw new InvalidDataException(
                        "DSP frame predictor/scale is invalid or disagrees with the initial header.");
                }

                firstFrame = false;
                var count = Math.Min(remainingSamples, SamplesPerFrame);
                if (destination != null)
                {
                    DecodeFrame(frame, coefficients, ref history1, ref history2, frameSamples[..count]);
                    for (var sample = 0; sample < count; sample++)
                    {
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(pcmBytes, 2), frameSamples[sample]);
                        pcmBytes += 2;
                    }
                }

                remainingSamples -= count;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (destination != null)
            {
                destination.Write(pcm[..pcmBytes]);
            }

            cancellationToken.ThrowIfCancellationRequested();
            remainingFrames -= frameCount;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var trailing = input.Read(encoded[..1]);
        cancellationToken.ThrowIfCancellationRequested();
        if (trailing != 0)
        {
            throw new InvalidDataException("DSP stream has bytes after its declared payload.");
        }
    }

    private static void DecodeFrame(ReadOnlySpan<byte> frame, ReadOnlySpan<short> coefficients,
        ref int history1, ref int history2, Span<short> samples)
    {
        var predictor = frame[0] >> 4;
        if (predictor > 7)
        {
            throw new InvalidDataException($"DSP frame has invalid predictor {predictor}");
        }

        var scale = 1 << (frame[0] & 0x0F);
        var coefficient1 = coefficients[predictor * 2];
        var coefficient2 = coefficients[predictor * 2 + 1];
        for (var index = 0; index < samples.Length; index++)
        {
            var packed = frame[1 + index / 2];
            var nibble = (index & 1) == 0 ? packed >> 4 : packed & 0x0F;
            if (nibble >= 8)
            {
                nibble -= 16;
            }

            var reconstructed = ((((long)nibble * scale) << 11) + 1024
                                                                + (long)coefficient1 * history1 +
                                                                (long)coefficient2 * history2) >> 11;
            var sample = (short)Math.Clamp(reconstructed, short.MinValue, short.MaxValue);
            samples[index] = sample;
            history2 = history1;
            history1 = sample;
        }
    }

    private static void ReadExactlyCancellable(Stream input, Span<byte> buffer, CancellationToken cancellationToken)
    {
        while (!buffer.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = input.Read(buffer);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                throw new EndOfStreamException(InvalidStreamMessage);
            }

            buffer = buffer[count..];
        }
    }

    private static void RejectInputCopy(string outputPath, byte[]? source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source == null || !File.Exists(outputPath))
        {
            return;
        }

        using var existing = new FileStream(outputPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        if (existing.Length != source.LongLength)
        {
            return;
        }

        Span<byte> buffer = stackalloc byte[16 * 1024];
        var offset = 0;
        while (offset < source.Length)
        {
            var count = Math.Min(buffer.Length, source.Length - offset);
            ReadExactlyCancellable(existing, buffer[..count], cancellationToken);
            if (!buffer[..count].SequenceEqual(source.AsSpan(offset, count)))
            {
                return;
            }

            offset += count;
        }

        throw new InvalidDataException("DSP output aliases an encoded input byte copy.");
    }

    private static FileStream OpenInput(string path)
    {
        return new FileStream(path,
            FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
    }

    private static WiiDspAudioProbeResult ToProbe(DspHeader header)
    {
        return new WiiDspAudioProbeResult(
            header.SampleCount, header.SampleRate, header.IsLooping, header.SampleCount / (double)header.SampleRate);
    }

    private static bool IsConversionFailure(Exception ex)
    {
        return ex is IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException;
    }
}
