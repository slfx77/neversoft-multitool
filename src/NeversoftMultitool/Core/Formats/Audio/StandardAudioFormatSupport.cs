using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Content-gated routing for ordinary RIFF/WAVE and Windows Media Audio.
///     WAV is already the Audio tab's destination format, so valid input is
///     copied losslessly. WMA is an ASF container and is decoded to PCM16 by
///     ffmpeg, the same optional dependency used for ATRAC3 and video.
/// </summary>
internal static class StandardAudioFormatSupport
{
    public static readonly string[] Extensions = [".wav", ".wma"];

    public static string? DetectFormat(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".wav" => "WAV",
            ".wma" => "WMA",
            _ => null
        };
    }

    /// <summary>Inspects borrowed WAVE memory through the same container rules used by streamed exports.</summary>
    /// <param name="data">The original container bytes, retained by the synchronous caller.</param>
    /// <returns>Legacy byte-rate duration, possibly unknown, or null for malformed ordinary WAVE.</returns>
    public static ProbeResult? ProbeWave(ReadOnlyMemory<byte> data)
    {
        using var input = new BorrowedMemoryReadStream(data);
        return ProbeWaveStreamAsync(input, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Inspects an ordinary WAVE source without requesting its whole payload.</summary>
    /// <param name="source">The borrowed asset whose archive owner or source lease remains with the caller.</param>
    /// <param name="cancellationToken">Cancels opening and bounded reads or validated seeks.</param>
    /// <returns>The admitted container's byte-rate duration, or null when container framing is malformed.</returns>
    /// <exception cref="IOException">Opening, reading or closing the independently owned cursor fails.</exception>
    /// <exception cref="OperationCanceledException">The original scan token is canceled.</exception>
    /// <remarks>Only the opened cursor is disposed. A compatibility OpenRead implementation may still buffer;
    /// real file and retained archive cursors remain bounded. No PCM or codec-decoding support is inferred.</remarks>
    internal static async Task<ProbeResult?> ProbeWaveAsync(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var input = source.OpenRead(cancellationToken);
        return await ProbeWaveStreamAsync(input, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Maps Shared's raw container fields to the existing signed byte-rate duration policy.</summary>
    /// <param name="input">The borrowed cursor positioned at its RIFF header.</param>
    /// <param name="cancellationToken">Cancels metadata inspection without taking input ownership.</param>
    /// <returns>Nullable duration on admission, or null only for invalid container framing.</returns>
    private static async Task<ProbeResult?> ProbeWaveStreamAsync(Stream input, CancellationToken cancellationToken)
    {
        try
        {
            var info = await WaveContainerReader.ReadAsync(input, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var duration = info.AvgBytesPerSecond > 0
                ? info.DataLength / (double)info.AvgBytesPerSecond
                : (double?)null;
            return new ProbeResult(duration is > 0 && double.IsFinite(duration.Value) ? duration : null);
        }
        catch (InvalidWaveContainerException)
        {
            return null;
        }
    }

    /// <summary>Inspects borrowed ASF memory through the shared bounded audio-container reader.</summary>
    /// <param name="data">Original container bytes retained by the synchronous caller.</param>
    /// <returns>Legacy preroll-adjusted duration, possibly unknown, or null for invalid audio-container framing.</returns>
    public static ProbeResult? ProbeWindowsMediaAudio(ReadOnlyMemory<byte> data)
    {
        using var input = new BorrowedMemoryReadStream(data);
        return ProbeWindowsMediaStreamAsync(input, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Inspects ASF audio metadata without requesting the source's whole payload.</summary>
    /// <param name="source">Borrowed asset whose source lease or archive owner remains with the caller.</param>
    /// <param name="cancellationToken">Cancels opening and bounded reads or verified seeks.</param>
    /// <returns>Existing nullable duration on admission, or null for malformed or video-only ASF.</returns>
    /// <exception cref="IOException">Opening, reading or closing the owned cursor fails.</exception>
    /// <exception cref="OperationCanceledException">The original scan token is canceled.</exception>
    /// <remarks>Only the independently opened cursor is disposed. OpenRead compatibility implementations may
    /// still buffer; no native codec availability or successful decoding is inferred from container admission.</remarks>
    internal static async Task<ProbeResult?> ProbeWindowsMediaAudioAsync(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var input = source.OpenRead(cancellationToken);
        return await ProbeWindowsMediaStreamAsync(input, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Maps the shared ASF reader's duration to the unchanged NMT metadata result.</summary>
    /// <param name="input">Borrowed stable cursor at the ASF header.</param>
    /// <param name="cancellationToken">Cancels inspection without taking cursor ownership.</param>
    /// <returns>Preroll-adjusted duration or null when container admission fails.</returns>
    private static async Task<ProbeResult?> ProbeWindowsMediaStreamAsync(Stream input,
        CancellationToken cancellationToken)
    {
        var info = await AsfAudioContainerReader.ReadAsync(input, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return info == null ? null : new ProbeResult(info.DurationSeconds);
    }

    /// <summary>
    ///     Converts a supported single-stream format, or returns <see langword="null" />
    ///     when <paramref name="audioFormat" /> belongs to another converter family.
    /// </summary>
    public static AudioConvertResult? ConvertToWav(
        string audioFormat,
        byte[] data,
        string outputStem,
        string outputDirectory)
    {
        return audioFormat.ToUpperInvariant() switch
        {
            "WAV" => CopyWave(data, outputStem, outputDirectory),
            "WMA" => ConvertWindowsMediaToWav(data, outputStem, outputDirectory, RunFfmpeg),
            _ => null
        };
    }

    /// <summary>Streams an ordinary WAV through shared validation and staging, owning only its opened cursor.</summary>
    /// <param name="source">The borrowed source whose caller retains any archive owner or job lease.</param>
    /// <param name="outputStem">The existing planned filename stem without path components.</param>
    /// <param name="outputDirectory">The existing output directory policy.</param>
    /// <param name="cancellationToken">Cancels opening, copying and the final publication boundary.</param>
    /// <returns>One written sample, the original malformed-WAV skipped result, or an output-error result.</returns>
    /// <exception cref="IOException">Opening, reading or retiring the owned source cursor fails.</exception>
    /// <exception cref="OperationCanceledException">The original job token is canceled before publication.</exception>
    /// <remarks>Reads from the opened cursor's current position. A supported remaining length is captured once;
    /// unknown-length forward streams are allowed. Shared copying is bounded, but an AssetSource compatibility
    /// OpenRead fallback may still allocate its complete payload. Every original suffix byte is retained.
    /// The cursor closes after the complete copy and before publication, permitting the original path as output.</remarks>
    internal static async Task<AudioConvertResult> CopyWaveAsync(AssetSource source, string outputStem,
        string outputDirectory, CancellationToken cancellationToken)
    {
        var input = source.OpenRead(cancellationToken);
        var closed = false;
        try
        {
            long? expectedLength;
            try
            {
                expectedLength = checked(input.Length - input.Position);
            }
            catch (NotSupportedException)
            {
                expectedLength = null;
            }

            using var observed = new AudioSourceReadStream(input);
            try
            {
                var outputPath = PrepareOutputPath(outputStem, outputDirectory);
                await WavePassthroughExporter.WriteAsync(observed, outputPath, expectedLength, overwrite: true,
                    validateBeforePublish: () => CloseWaveInput(input, ref closed), cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                return new AudioConvertResult { Success = true, SamplesWritten = 1 };
            }
            catch (Exception error)
            {
                observed.ThrowIfReadFailed(error);
                if (error is OperationCanceledException)
                {
                    throw;
                }

                return error is InvalidWaveContainerException
                    ? NotThisFormat("Not a complete, playable RIFF/WAVE file")
                    : new AudioConvertResult { ErrorMessage = error.Message };
            }
        }
        finally
        {
            CloseWaveInput(input, ref closed);
        }
    }

    /// <summary>Closes an owned WAV cursor before publication or while unwinding failed preparation.</summary>
    /// <param name="input">The exact cursor opened by this conversion.</param>
    /// <param name="closed">Tracks successful closure so the publication callback and finally do not close it twice.</param>
    /// <exception cref="IOException">The source cursor cannot close successfully.</exception>
    private static void CloseWaveInput(Stream input, ref bool closed)
    {
        if (!closed)
        {
            input.Dispose();
            closed = true;
        }
    }

    private static AudioConvertResult CopyWave(byte[] data, string outputStem, string outputDirectory)
    {
        if (ProbeWave(data) == null)
        {
            return NotThisFormat("Not a complete, playable RIFF/WAVE file");
        }

        try
        {
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            var stagedOutputPath = CreateStagedOutputPath(outputDirectory);
            try
            {
                File.WriteAllBytes(stagedOutputPath, data);
                File.Move(stagedOutputPath, outputPath, true);
            }
            finally
            {
                TryDelete(stagedOutputPath);
            }

            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Preserves prepared WMA bytes and the existing injected pathname transcoder contract.</summary>
    /// <param name="data">The original prepared payload, admitted before any output is prepared.</param>
    /// <param name="outputStem">The preplanned filename stem.</param>
    /// <param name="outputDirectory">The existing destination directory.</param>
    /// <param name="transcoder">The synchronous decoder which consumes the retained temporary WMA pathname.</param>
    /// <returns>The unchanged skipped, successful or ordinary failed conversion result.</returns>
    internal static AudioConvertResult ConvertWindowsMediaToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        WmaTranscoder transcoder)
    {
        if (ProbeWindowsMediaAudio(data) == null)
        {
            return NotThisFormat("Not an ASF container with a valid audio stream");
        }

        var stagingDirectory = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Wma");
        var inputPath = Path.Combine(stagingDirectory, $"{Guid.NewGuid():N}.wma");
        try
        {
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            Directory.CreateDirectory(stagingDirectory);
            File.WriteAllBytes(inputPath, data);
            return ProcessWindowsMediaOutputAsync(inputPath, outputPath, outputDirectory,
                (input, output, _) =>
                {
                    var success = transcoder(input, output, out var error);
                    return Task.FromResult((success, error));
                }, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDelete(inputPath);
        }
    }

    /// <summary>Stages an unprepared WMA cursor with bounded memory and admits the exact child-readable ASF bytes.</summary>
    /// <param name="source">The borrowed asset whose archive owner or job lease remains with the caller.</param>
    /// <param name="outputStem">The unchanged preplanned filename stem.</param>
    /// <param name="outputDirectory">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels input preparation, decoding and publication using the original caller token.</param>
    /// <param name="transcoder">Optional test decoder; null selects the maintained Shared FFmpeg process runner.</param>
    /// <returns>The original malformed-ASF skipped result, one successful output, or an ordinary output/decoder error.</returns>
    /// <exception cref="IOException">Opening, reading or closing the original source cursor fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels before publication.</exception>
    /// <exception cref="AggregateException">Source failure and an independent cleanup failure both occur.</exception>
    /// <remarks>Only the opened cursor and private process-input file are owned. The cursor closes before decoding;
    /// the protected private input remains available until decoding and WAV validation complete, then retires before
    /// publication. Cancellation retains its exception and token when cleanup also fails, with that failure attached
    /// in Data. Compatibility OpenRead implementations may still materialize their payload. Prepared input supplied
    /// to the common operation retains the legacy route.</remarks>
    internal static async Task<AudioConvertResult> ConvertWindowsMediaToWavAsync(AssetSource source,
        string outputStem, string outputDirectory, CancellationToken cancellationToken,
        Func<string, string, CancellationToken, Task<(bool Success, string Error)>>? transcoder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        var (prepared, preparationResult) = await PrepareWindowsMediaInputAsync(source, cancellationToken)
            .ConfigureAwait(false);
        if (preparationResult is not null)
        {
            return preparationResult;
        }

        var inputOwner = prepared
            ?? throw new InvalidOperationException("WMA input preparation returned no retained input.");
        AudioConvertResult? result = null;
        Exception? failure = null;
        var inputRetirementAttempted = false;
        try
        {
            using (var inspected = new FileStream(inputOwner.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                       4096, FileOptions.Asynchronous | FileOptions.RandomAccess))
            {
                if (await AsfAudioContainerReader.ReadAsync(inspected, inputOwner.Length, cancellationToken)
                        .ConfigureAwait(false) is null)
                {
                    result = NotThisFormat("Not an ASF container with a valid audio stream");
                }
            }

            if (result is null)
            {
                var outputPath = PrepareOutputPath(outputStem, outputDirectory);
                result = await ProcessWindowsMediaOutputAsync(inputOwner.Path, outputPath, outputDirectory,
                    transcoder ?? RunFfmpegAsync, cancellationToken, async () =>
                    {
                        inputRetirementAttempted = true;
                        await inputOwner.DisposeAsync().ConfigureAwait(false);
                    }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException error)
        {
            failure = error;
        }
        catch (Exception error)
        {
            failure = error;
            result = new AudioConvertResult { ErrorMessage = error.Message };
        }
        finally
        {
            if (!inputRetirementAttempted)
            {
                var cleanupFailure = await RetireWindowsMediaInputAsync(inputOwner, null, null).ConfigureAwait(false);
                if (cleanupFailure is not null)
                {
                    (failure, result) = ApplyWindowsMediaCleanupFailure(failure, result, cleanupFailure);
                }
            }
        }
        if (failure is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result ?? throw new InvalidOperationException("WMA conversion returned no result.");
    }

    /// <summary>Retains a canceled operation or reports independent private-input cleanup alongside an ordinary result.</summary>
    /// <param name="failure">The original decoder exception, including caller cancellation, if one occurred.</param>
    /// <param name="result">The existing skipped or failed conversion result, if one was observed.</param>
    /// <param name="cleanupFailure">The original exception from the single private-input retirement attempt.</param>
    /// <returns>The original cancellation with attached cleanup or an ordinary failed result describing both failures.</returns>
    private static (Exception? Failure, AudioConvertResult? Result) ApplyWindowsMediaCleanupFailure(Exception? failure,
        AudioConvertResult? result, Exception cleanupFailure)
    {
        if (failure is OperationCanceledException)
        {
            return (CombineWindowsMediaFailure(failure, cleanupFailure), result);
        }
        var message = result?.ErrorMessage ?? failure?.Message;
        return (failure, new AudioConvertResult
        {
            ErrorMessage = string.IsNullOrEmpty(message) ? cleanupFailure.Message
                : $"{message}; WMA input cleanup failed: {cleanupFailure.Message}"
        });
    }

    /// <summary>Copies one original cursor through Shared staging and closes it before child decoding or publication.</summary>
    /// <param name="source">The borrowed original asset.</param>
    /// <param name="cancellationToken">The exact conversion token.</param>
    /// <returns>A retained private input or an ordinary staging error; original source and cancellation failures propagate.</returns>
    /// <remarks>A captured seekable remainder bounds disk use and detects changed length. Unknown forward cursors use
    /// long.MaxValue without adding an arbitrary format limit. Source reads use only Shared's fixed copy buffer.</remarks>
    private static async Task<(MediaProcessInputFile? Input, AudioConvertResult? Result)> PrepareWindowsMediaInputAsync(
        AssetSource source, CancellationToken cancellationToken)
    {
        var input = source.OpenRead(cancellationToken);
        MediaProcessInputFile? prepared = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        Exception? stagingFailure = null;
        try
        {
            var expectedLength = GetWindowsMediaInputLength(input);
            using var observed = new AudioSourceReadStream(input);
            try
            {
                prepared = await MediaProcessInputFile.CreateAsync(observed, expectedLength ?? long.MaxValue,
                    cancellationToken).ConfigureAwait(false);
                if (expectedLength is { } expected && prepared.Length != expected)
                {
                    throw new IOException("WMA source length changed during input preparation.");
                }
            }
            catch (Exception error)
            {
                observed.ThrowIfReadFailed(error);
                if (error is OperationCanceledException)
                {
                    throw;
                }
                stagingFailure = error;
                result = new AudioConvertResult { ErrorMessage = error.Message };
            }
        }
        catch (Exception error)
        {
            failure = error;
        }

        try
        {
            await input.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = CombineWindowsMediaFailure(failure ?? stagingFailure, error);
        }
        if (failure is null && cancellationToken.IsCancellationRequested)
        {
            failure = new OperationCanceledException(cancellationToken);
        }
        if (failure is not null || result is not null)
        {
            failure = await RetireWindowsMediaInputAsync(prepared, failure, stagingFailure).ConfigureAwait(false);
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }
        return (prepared, result);
    }

    /// <summary>Observes a seekable cursor's remaining extent without querying forward-only stream geometry.</summary>
    /// <param name="input">The original caller-owned conversion cursor.</param>
    /// <returns>The supported nonnegative remaining length, or null when length/position observations are unavailable.</returns>
    /// <exception cref="IOException">The cursor position exceeds its reported length or a geometry query fails.</exception>
    private static long? GetWindowsMediaInputLength(Stream input)
    {
        if (!input.CanSeek)
        {
            return null;
        }
        try
        {
            var remaining = checked(input.Length - input.Position);
            return remaining >= 0 ? remaining : throw new IOException("WMA source position exceeds its length.");
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Attempts private-input cleanup after preparation fails without losing independent source failures.</summary>
    /// <param name="prepared">The private input created before a length or source-close failure, if any.</param>
    /// <param name="failure">A source or cancellation exception which must propagate.</param>
    /// <param name="stagingFailure">The original ordinary staging error, retained if cleanup also fails.</param>
    /// <returns>The primary failure with cancellation-safe cleanup diagnostics, or an ordinary aggregate of failures.</returns>
    private static async Task<Exception?> RetireWindowsMediaInputAsync(MediaProcessInputFile? prepared,
        Exception? failure, Exception? stagingFailure)
    {
        if (prepared is null)
        {
            return failure;
        }
        try
        {
            await prepared.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return CombineWindowsMediaFailure(failure ?? stagingFailure, error);
        }
        return failure;
    }

    /// <summary>Preserves cancellation identity with attached cleanup diagnostics or combines ordinary input failures.</summary>
    /// <param name="failure">The earlier original exception, if any.</param>
    /// <param name="cleanupFailure">The original close or private-input cleanup exception.</param>
    /// <returns>The cleanup exception alone, the original cancellation with cleanup in Data, or an ordinary aggregate.</returns>
    private static Exception CombineWindowsMediaFailure(Exception? failure, Exception cleanupFailure)
    {
        if (failure is OperationCanceledException)
        {
            failure.Data["StandardAudioFormatSupport.WmaInputCleanupFailure"] =
                failure.Data["StandardAudioFormatSupport.WmaInputCleanupFailure"] is Exception previous
                    ? new AggregateException("WMA input cleanup failed.", previous, cleanupFailure) : cleanupFailure;
            return failure;
        }
        return failure is null ? cleanupFailure
            : new AggregateException("WMA input preparation and cleanup failed.", failure, cleanupFailure);
    }

    /// <summary>Runs one admitted WMA decoder and validates its staged WAV before replacing the destination.</summary>
    /// <param name="inputPath">The private admitted ASF file, retained until decoder completion.</param>
    /// <param name="outputPath">The validated final WAV pathname.</param>
    /// <param name="outputDirectory">The destination containing the private output stage.</param>
    /// <param name="transcoder">The original decoder or the Shared process implementation.</param>
    /// <param name="cancellationToken">The original caller token, checked again immediately before publication.</param>
    /// <param name="beforePublish">Optional private-input retirement after decoding/validation and before destination replacement.</param>
    /// <returns>The existing successful or failed conversion result, preserving any completed destination on failure.</returns>
    /// <exception cref="OperationCanceledException">The caller or injected decoder cancels before publication.</exception>
    private static async Task<AudioConvertResult> ProcessWindowsMediaOutputAsync(string inputPath, string outputPath,
        string outputDirectory, Func<string, string, CancellationToken, Task<(bool Success, string Error)>> transcoder,
        CancellationToken cancellationToken, Func<Task>? beforePublish = null)
    {
        var stagedOutputPath = CreateStagedOutputPath(outputDirectory);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decoded = await transcoder(inputPath, stagedOutputPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!decoded.Success)
            {
                return new AudioConvertResult { ErrorMessage = decoded.Error };
            }
            if (!File.Exists(stagedOutputPath)
                || await ProbeWaveAsync(new FileSystemAssetSource(stagedOutputPath), cancellationToken)
                    .ConfigureAwait(false) is null)
            {
                return new AudioConvertResult { ErrorMessage = "ffmpeg produced no playable WAV audio" };
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (beforePublish is not null)
            {
                await beforePublish().ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedOutputPath, outputPath, true);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        finally
        {
            TryDelete(stagedOutputPath);
        }
    }

    /// <summary>Preserves the synchronous prepared-payload transcoder contract through Shared's owned async runner.</summary>
    /// <param name="inputPath">The retained admitted WMA pathname.</param>
    /// <param name="outputPath">The staged PCM16 WAV pathname.</param>
    /// <param name="error">The original missing-codec, timeout or process diagnostic wording.</param>
    /// <returns>True when the decoder exits successfully and creates an output file.</returns>
    private static bool RunFfmpeg(string inputPath, string outputPath, out string error)
    {
        var result = RunFfmpegAsync(inputPath, outputPath, CancellationToken.None).GetAwaiter().GetResult();
        error = result.Error;
        return result.Success;
    }

    /// <summary>Uses Shared's bounded diagnostics and process retirement with the legacy 120-second WMA deadline.</summary>
    /// <param name="inputPath">The retained child-readable ASF input.</param>
    /// <param name="outputPath">The staged output file.</param>
    /// <param name="cancellationToken">Caller cancellation, distinguished from the private decoding timeout.</param>
    /// <returns>The unchanged success/error interpretation of FFmpeg's exit and diagnostics.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation propagates with its original token.</exception>
    private static async Task<(bool Success, string Error)> RunFfmpegAsync(string inputPath, string outputPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
        if (ffmpeg == null)
        {
            return (false, "ffmpeg not found on PATH");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-y", "-loglevel", "error", "-i", inputPath,
                     "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", outputPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        try
        {
            var result = await MediaProcessRunner.RunAsync(startInfo,
                new MediaProcessOptions(completionGrace: TimeSpan.FromSeconds(120), diagnosticName: "Audio"),
                deadline.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            deadline.Token.ThrowIfCancellationRequested();
            if (result.ExitCode == 0 && File.Exists(outputPath))
            {
                return (true, "");
            }
            return (false, string.IsNullOrWhiteSpace(result.StandardError)
                ? $"ffmpeg exited with code {result.ExitCode}" : result.StandardError.Trim());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return (false, "ffmpeg timed out while decoding WMA audio");
        }
        catch (TimeoutException)
        {
            return (false, "ffmpeg timed out while decoding WMA audio");
        }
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

        Directory.CreateDirectory(outputDirectory);
        return Path.Combine(outputDirectory, outputStem + ".wav");
    }

    private static string CreateStagedOutputPath(string outputDirectory)
    {
        return Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.wav");
    }

    private static AudioConvertResult NotThisFormat(string error)
    {
        return new AudioConvertResult { Skipped = true, ErrorMessage = error };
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
            // Best-effort cleanup for staged or failed outputs.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup for staged or failed outputs.
        }
    }

    internal delegate bool WmaTranscoder(string inputPath, string outputPath, out string error);

    internal readonly record struct ProbeResult(double? DurationSeconds);
}
