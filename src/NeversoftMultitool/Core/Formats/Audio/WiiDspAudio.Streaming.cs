using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

public static partial class WiiDspAudio
{
    private const int FramesPerBlock = 512;
    private const string InvalidStreamMessage = "Not a complete Nintendo DSP-ADPCM stream";

    /// <summary>The existing encoded frame extent used by independently positioned playback cursors.</summary>
    internal static int PlaybackFrameSize => FrameSize;

    /// <summary>The existing maximum number of authored samples in one decoded frame.</summary>
    internal static int PlaybackSamplesPerFrame => SamplesPerFrame;

    /// <summary>Recognizes a coherent header, validates every predictor and exact EOF, then restores frame-zero admission.</summary>
    /// <remarks>Arbitrary bytes decline; corruption after coherent header recognition and original I/O failures propagate.</remarks>
    internal static WiiDspAudioProbeResult? AdmitPlayback(Stream input, Span<byte> rawHeader,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = 0;
        var read = 0;
        while (read < HeaderSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = input.Read(rawHeader.Slice(read, HeaderSize - read));
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                return null;
            }
            read += count;
        }
        if (!TryReadStreamHeader(rawHeader, null, out var header))
        {
            return null;
        }
        var encodedLength = ((long)header.SampleCount + SamplesPerFrame - 1) / SamplesPerFrame * FrameSize;
        if (input.Length != HeaderSize + encodedLength)
        {
            throw new InvalidDataException(InvalidStreamMessage);
        }
        if (header.SampleCount > (uint.MaxValue - 36L) / sizeof(short))
        {
            throw new InvalidDataException("DSP PCM exceeds the WAV RIFF size limit.");
        }
        ProcessFrames(input, null, rawHeader, header, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = HeaderSize;
        return ToProbe(header);
    }

    /// <summary>Initializes the exact predictor coefficients and signed histories already used by conversion.</summary>
    internal static void InitializePlaybackState(ReadOnlySpan<byte> rawHeader, Span<short> coefficients,
        out int history1, out int history2)
    {
        for (var index = 0; index < coefficients.Length; index++)
        {
            coefficients[index] =
                BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(CoefficientOffset + index * 2, 2));
        }
        history1 = BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(InitialHistory1Offset, 2));
        history2 = BinaryPrimitives.ReadInt16BigEndian(rawHeader.Slice(InitialHistory2Offset, 2));
    }

    /// <summary>Reads one original frame and invokes the sole DSP recurrence, preserving a partial authored final frame.</summary>
    internal static void ReadPlaybackFrame(Stream input, Span<byte> frame, ReadOnlySpan<short> coefficients,
        ref int history1, ref int history2, Span<short> samples, CancellationToken cancellationToken)
    {
        ReadExactlyCancellable(input, frame, cancellationToken);
        DecodeFrame(frame, coefficients, ref history1, ref history2, samples);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Validates an original DSP occurrence through one owned readable cursor without a payload snapshot.</summary>
    /// <param name="source">The borrowed asset; its archive and source lease remain retained by the caller.</param>
    /// <param name="cancellationToken">Cancels opening and every bounded header, frame and exact-EOF read.</param>
    /// <returns>The byte probe's sample count, sample rate, loop flag and duration, or null for malformed content.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access or owned-cursor retirement fails.</exception>
    /// <remarks>Both seekable and forward-only inputs reuse the existing complete stream validator. Work is linear
    /// in the declared encoded extent with fixed-size frame storage; this adapter adds no PCM or encoded payload array.
    /// Sources implementing only ReadBytes retain their existing OpenRead compatibility buffering.
    /// Original input failures retain their identity even when the validator rejects malformed DSP content.
    /// Failed retirement remains available through the existing audio input owner before the caller releases its lease.</remarks>
    public static WiiDspAudioProbeResult? ProbeSource(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.ExecuteReadable(source, input => ProbeStream(input, cancellationToken), cancellationToken);
    }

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
    ///     Physical assets stream directly. Other assets complete a Shared seekable snapshot
    ///     and close their original cursor before codec admission. Capture and comparison use
    ///     bounded buffers while protecting the known carrier and exact encoded entry copies.
    /// </summary>
    /// <param name="source">The exact borrowed asset whose owner or archive lease remains retained by its caller.</param>
    /// <param name="outputStem">The existing plain output basename, validated after DSP preflight.</param>
    /// <param name="outputDirectory">The existing WAV destination.</param>
    /// <param name="cancellationToken">Cancels capture, validation, decoding and publication boundaries.</param>
    /// <returns>The existing DSP counts, skipped preflight or ordinary conversion failure.</returns>
    /// <exception cref="ArgumentNullException">The original source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels capture or conversion.</exception>
    /// <exception cref="IOException">Owned input retirement fails; the original exception retains retryable prerequisites.</exception>
    /// <remarks>Sources implementing only ReadBytes retain their compatibility buffering. Before releasing the
    /// source lease, callers retain AudioSourceInput.GetRetirement for any propagated marked failure.</remarks>
    public static AudioConvertResult ConvertToWav(
        AssetSource source, string outputStem, string outputDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        if (source is NintendoSfxSampleSource sample)
        {
            return sample.Export(outputStem, outputDirectory, cancellationToken);
        }
        if (source.FileSystemPath is { } path)
        {
            return ConvertToWav(path, outputStem, outputDirectory, cancellationToken);
        }

        try
        {
            if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
            {
                throw new InvalidDataException(
                    $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
            }

            var carrierPath = (source as ArchiveAssetSource)?.Backend.ArchivePath;
            var snapshot = AudioSourceInput.PrepareSnapshot(source, cancellationToken);
            AudioConvertResult? result = null;
            Exception? failure = null;
            try
            {
                result = ConvertStreamToWav(snapshot.Stream, snapshot.Stream, outputStem, outputDirectory,
                    [carrierPath], cancellationToken);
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
        catch (Exception ex) when (IsConversionFailure(ex) && AudioSourceInput.GetRetirement(ex) is null)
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
        return ConvertStreamToWav(input, input, outputStem, outputDirectory, protectedPaths, cancellationToken);
    }

    /// <summary>Converts one retained DSP bank view and protects its original payload and metadata paths.</summary>
    internal static AudioConvertResult ConvertBankSample(Stream input, string outputStem, string outputDirectory,
        IReadOnlyList<string?> protectedPaths, CancellationToken cancellationToken)
        => ConvertStreamToWav(input, null, outputStem, outputDirectory, protectedPaths, cancellationToken);

    /// <summary>Validates the complete borrowed DSP input before staging one protected PCM16 WAV.</summary>
    /// <param name="input">The seekable source positioned at the start of its complete encoded extent.</param>
    /// <param name="encodedSource">The same complete encoded cursor for byte-copy protection, or null for the physical route.</param>
    /// <param name="outputStem">The existing output basename.</param>
    /// <param name="outputDirectory">The captured destination directory.</param>
    /// <param name="protectedPaths">Original physical input or archive carrier paths protected during publication.</param>
    /// <param name="cancellationToken">Cancels validation, comparison, decoding and publication.</param>
    /// <returns>The existing success, skipped preflight or ordinary failure result.</returns>
    /// <exception cref="OperationCanceledException">The original request cancels processing.</exception>
    private static AudioConvertResult ConvertStreamToWav(
        Stream input, Stream? encodedSource, string outputStem, string outputDirectory,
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
            RejectInputCopy(outputPath, encodedSource, cancellationToken);
            TransactionalOutputFile.WriteTransactionally(outputPath, protectedPaths, stagedPath =>
            {
                using (var output = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    WriteWave(output, input, cancellationToken);
                }
                // The transaction pins the resolved parent before invoking us. Recheck
                // that actual publication entry, not a possibly retargeted directory link.
                var pinnedOutputPath = Path.Combine(Path.GetDirectoryName(stagedPath)!, Path.GetFileName(outputPath));
                RejectInputCopy(pinnedOutputPath, encodedSource, cancellationToken);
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
        InitializePlaybackState(rawHeader, coefficients, out var history1, out var history2);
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

    /// <summary>Rejects an existing encoded copy with bounded reads while restoring the borrowed source cursor.</summary>
    /// <param name="outputPath">The original or pinned publication entry to protect.</param>
    /// <param name="source">The complete encoded input, or null for the existing physical-path route.</param>
    /// <param name="cancellationToken">Cancels every bounded comparison read.</param>
    /// <exception cref="InvalidDataException">The output is an exact encoded input copy.</exception>
    /// <exception cref="IOException">The existing output or borrowed source cannot be read or restored.</exception>
    /// <exception cref="OperationCanceledException">Comparison is canceled.</exception>
    private static void RejectInputCopy(string outputPath, Stream? source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source == null || !File.Exists(outputPath))
        {
            return;
        }

        using var existing = new FileStream(outputPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        if (existing.Length != source.Length)
        {
            return;
        }

        Span<byte> buffer = stackalloc byte[16 * 1024];
        Span<byte> original = stackalloc byte[16 * 1024];
        var savedPosition = source.Position;
        try
        {
            source.Position = 0;
            for (long offset = 0; offset < source.Length;)
            {
                var count = (int)Math.Min(buffer.Length, source.Length - offset);
                ReadExactlyCancellable(existing, buffer[..count], cancellationToken);
                ReadExactlyCancellable(source, original[..count], cancellationToken);
                if (!buffer[..count].SequenceEqual(original[..count]))
                {
                    return;
                }

                offset += count;
            }
        }
        finally
        {
            source.Position = savedPosition;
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
