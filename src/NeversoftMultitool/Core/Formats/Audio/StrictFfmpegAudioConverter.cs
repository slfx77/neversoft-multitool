using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Shared fail-closed ffmpeg bridge for single-stream compressed audio.
///     Inputs staged from archives use unguessable names, decoder output is
///     validated before publication, and an existing destination is untouched
///     unless a complete PCM16 WAV has been produced.
/// </summary>
internal static class StrictFfmpegAudioConverter
{
    internal static AudioConvertResult ConvertPath(
        string inputPath,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        int channels,
        string formatName,
        AudioPcmTranscoder? transcoder = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ConvertValidatedInput(
            inputPath,
            outputStem,
            outputDirectory,
            sampleRate,
            channels,
            formatName,
            transcoder ?? RunFfmpeg, cancellationToken);
    }

    internal static AudioConvertResult ConvertBytes(
        byte[] data,
        string stagedExtension,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        int channels,
        string formatName,
        AudioPcmTranscoder? transcoder = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        if (string.IsNullOrWhiteSpace(stagedExtension)
            || stagedExtension[0] != '.'
            || stagedExtension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("A safe staged-file extension is required.", nameof(stagedExtension));
        }

        string? stagedInputPath = null;
        try
        {
            // Keep owned scratch in the caller's output area, not a global temp
            // directory. Validate the final name before creating any scratch.
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            RejectInputCopy(outputPath, data, cancellationToken);
            Directory.CreateDirectory(outputDirectory);
            stagedInputPath = Path.Combine(
                outputDirectory, $".{Guid.NewGuid():N}{stagedExtension}");
            using (var stagedInput = new FileStream(
                       stagedInputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       81920, FileOptions.Asynchronous))
            {
                stagedInput.WriteAsync(data.AsMemory(), cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            return ConvertValidatedInput(
                stagedInputPath,
                outputStem,
                outputDirectory,
                sampleRate,
                channels,
                formatName,
                transcoder ?? RunFfmpeg, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDelete(stagedInputPath);
        }
    }

    /// <summary>Stages one original source with bounded memory, validates that exact input and reuses strict WAV publication.</summary>
    /// <param name="source">The asset retained by its caller; only its newly opened cursor is owned here.</param>
    /// <param name="outputStem">The existing explicit file-name stem.</param>
    /// <param name="outputDirectory">The existing destination directory.</param>
    /// <param name="formatName">The original diagnostic format label.</param>
    /// <param name="unsupportedMessage">The original skipped-format message.</param>
    /// <param name="probe">The existing strict metadata gate over the protected staged input.</param>
    /// <param name="transcoder">The existing optional final PCM decoder seam; null uses the unchanged FFmpeg runner.</param>
    /// <param name="cancellationToken">The caller's original preparation and decoder token.</param>
    /// <returns>The existing skipped, successful or ordinary staging/decoder/output failure result.</returns>
    /// <exception cref="IOException">An original source read, extent query or cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original cancellation propagates, including its token.</exception>
    /// <remarks>One Shared private process input replaces the encoded array. Its original cursor closes before decoding;
    /// the private input remains retained through decoding, bounded alias checks and output publication. Existing
    /// prepared byte APIs remain unchanged. This synchronous decoder seam is for existing background workers/CLI;
    /// async input/retirement continuations never capture a UI context. Cleanup is attempted once, with independent
    /// failures retained in Data["StrictFfmpegAudioConverter.InputCleanupFailure"] for thrown source/cancellation errors.
    /// After an ordinary result, independent retirement failure is traced without changing an already published result,
    /// retaining the existing byte converter's best-effort input-cleanup boundary.</remarks>
    internal static async Task<AudioConvertResult> ConvertSourceAsync(AssetSource source, string outputStem,
        string outputDirectory, string formatName, string unsupportedMessage,
        Func<Stream, CancellationToken, (int SampleRate, int Channels)?> probe,
        AudioPcmTranscoder? transcoder = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(probe);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        using var observed = new AudioSourceReadStream(input);
        MediaProcessInputFile? prepared = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        Exception? preparationFailure = null;
        var propagateFailure = false;
        try
        {
            var expectedLength = GetSourceRemainingLength(input);
            try
            {
                prepared = await MediaProcessInputFile.CreateAsync(observed, expectedLength ?? Array.MaxLength,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // Source errors stay outside ordinary staging/output failure results.
                observed.ThrowIfSourceFailed();
                if (error is OperationCanceledException)
                {
                    throw;
                }
                cancellationToken.ThrowIfCancellationRequested();
                preparationFailure = error;
                result = new AudioConvertResult { ErrorMessage = error.Message };
            }
            if (prepared != null && expectedLength is { } expected && prepared.Length != expected)
            {
                throw new IOException("Compressed audio source length changed during input preparation.");
            }
        }
        catch (Exception error)
        {
            failure = error;
            propagateFailure = true;
        }
        try
        {
            await input.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (failure != null)
            {
                AttachInputCleanupFailure(failure, error);
            }
            else
            {
                failure = error;
                propagateFailure = true;
                if (preparationFailure != null)
                {
                    failure.Data["StrictFfmpegAudioConverter.PreparationFailure"] = preparationFailure;
                }
            }
        }

        if (failure == null && result == null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var retained = prepared ?? throw new InvalidOperationException("Audio input preparation returned no owner.");
                (int SampleRate, int Channels)? metadata;
                using (var inspected = File.OpenRead(retained.Path))
                {
                    metadata = probe(inspected, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (metadata is not { } admitted)
                {
                    result = new AudioConvertResult { Skipped = true, ErrorMessage = unsupportedMessage };
                }
                else
                {
                    result = ConvertValidatedInput(retained.Path, outputStem, outputDirectory,
                        admitted.SampleRate, admitted.Channels, formatName, transcoder ?? RunFfmpeg, cancellationToken);
                }
            }
            catch (Exception error)
            {
                failure = error;
                if (error is not OperationCanceledException && cancellationToken.IsCancellationRequested)
                {
                    failure = new OperationCanceledException("Compressed audio conversion was canceled.", error,
                        cancellationToken);
                }
                propagateFailure = failure is OperationCanceledException;
                result = new AudioConvertResult { ErrorMessage = error.Message };
            }
        }
        if (prepared != null)
        {
            try
            {
                await prepared.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                if (failure != null)
                {
                    AttachInputCleanupFailure(failure, cleanupFailure);
                }
                if (!propagateFailure)
                {
                    // Publication has already completed or failed; never imply that cleanup prevented a published WAV.
                    Trace.TraceError("Compressed audio input cleanup failed: {0}", cleanupFailure);
                }
            }
        }
        if (failure != null && propagateFailure)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result ?? throw new InvalidOperationException("Source audio conversion returned no result.");
    }

    /// <summary>Captures the original supported remainder while retaining the practical byte-input size ceiling.</summary>
    /// <param name="source">The owned cursor, positioned at the original source remainder.</param>
    /// <returns>A supported nonnegative remainder, or null when seeking is unavailable.</returns>
    /// <exception cref="IOException">The source reports an invalid or formerly unbufferable extent.</exception>
    private static long? GetSourceRemainingLength(Stream source)
    {
        if (!source.CanSeek)
        {
            return null;
        }
        long length;
        try
        {
            length = checked(source.Length - source.Position);
        }
        catch (NotSupportedException)
        {
            return null;
        }
        if (length < 0 || length > Array.MaxLength)
        {
            throw new IOException("Compressed audio source exceeds its valid byte-input extent.");
        }
        return length;
    }

    /// <summary>Preserves a primary source/cancellation exception while retaining independent retirement diagnostics.</summary>
    /// <param name="primary">The exact original exception that must escape.</param>
    /// <param name="cleanup">The independent retirement exception.</param>
    private static void AttachInputCleanupFailure(Exception primary, Exception cleanup)
    {
        if (ReferenceEquals(primary, cleanup))
        {
            return;
        }
        const string key = "StrictFfmpegAudioConverter.InputCleanupFailure";
        var earlier = primary.Data[key] as Exception;
        if (ReferenceEquals(earlier, cleanup)
            || earlier is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions.Any(error => ReferenceEquals(error, cleanup)))
        {
            return;
        }
        primary.Data[key] = earlier is null ? cleanup : new AggregateException(earlier, cleanup);
    }

    private static AudioConvertResult ConvertValidatedInput(
        string inputPath,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        int channels,
        string formatName,
        AudioPcmTranscoder transcoder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            TransactionalOutputFile.WriteTransactionally(outputPath, [inputPath], stagedOutputPath =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var decoded = transcoder(inputPath, stagedOutputPath, out var error, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!decoded)
                {
                    throw new InvalidDataException(error);
                }

                if (!File.Exists(stagedOutputPath)
                    || !XmaRiffAudio.IsPcm16WaveFile(stagedOutputPath, sampleRate, channels, cancellationToken))
                {
                    throw new InvalidDataException(
                        $"ffmpeg produced no playable PCM16 WAV with the authored {formatName} audio layout");
                }

                cancellationToken.ThrowIfCancellationRequested();
            }, cancellationToken);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    internal static bool RunFfmpeg(
        string inputPath, string outputPath, out string error, CancellationToken cancellationToken = default)
    {
        return RunFfmpegCore(inputPath, outputPath, false, out error, cancellationToken);
    }

    /// <summary>
    ///     Decoder-errors-are-fatal variant for rewrapped streams whose entire
    ///     authored payload has already passed a strict structural parser.
    /// </summary>
    internal static bool RunFfmpegWithXError(
        string inputPath, string outputPath, out string error, CancellationToken cancellationToken = default)
    {
        return RunFfmpegCore(inputPath, outputPath, true, out error, cancellationToken);
    }

    private static bool RunFfmpegCore(
        string inputPath,
        string outputPath,
        bool failOnDecodeError,
        out string error,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
        if (ffmpeg == null)
        {
            error = "ffmpeg not found on PATH";
            return false;
        }

        var startInfo = CreateStartInfo(ffmpeg, inputPath, outputPath, failOnDecodeError);
        try
        {
            var result = AudioProcessRunner.RunAsync(startInfo, cancellationToken).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode == 0 && File.Exists(outputPath))
            {
                error = "";
                return true;
            }

            error = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"ffmpeg exited with code {result.ExitCode}"
                : result.StandardError.Trim();
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = ex.Message;
            return false;
        }
    }

    internal static ProcessStartInfo CreateStartInfo(
        string ffmpeg, string inputPath, string outputPath, bool failOnDecodeError)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-y", "-nostdin", "-loglevel", "error", "-i", inputPath,
                     "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-f", "wav", outputPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (failOnDecodeError)
        {
            startInfo.ArgumentList.Insert(1, "-xerror");
        }

        return startInfo;
    }

    private static string PrepareOutputPath(string outputStem, string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputStem)
            || Path.IsPathRooted(outputStem)
            || !Path.GetFileName(outputStem).Equals(outputStem, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Output stem must be a non-empty file-name stem without path components.",
                nameof(outputStem));
        }

        return Path.Combine(outputDirectory, outputStem + ".wav");
    }

    private static void RejectInputCopy(string outputPath, byte[] data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length != data.LongLength)
        {
            return;
        }

        using var existing = File.OpenRead(outputPath);
        var buffer = new byte[64 * 1024];
        for (var offset = 0; offset < data.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(buffer.Length, data.Length - offset);
            existing.ReadExactly(buffer.AsSpan(0, length));
            if (!buffer.AsSpan(0, length).SequenceEqual(data.AsSpan(offset, length)))
            {
                return;
            }

            offset += length;
        }

        throw new InvalidDataException("output path is byte-identical to the protected compressed audio input");
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup for staged inputs and failed outputs.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup for staged inputs and failed outputs.
        }
    }
}
