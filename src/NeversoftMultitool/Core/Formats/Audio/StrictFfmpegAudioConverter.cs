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
    /// <summary>The existing mobile decoder's whole-run deadline, in milliseconds.</summary>
    internal const int MobileDecodeTimeoutMilliseconds = 120000;

    /// <summary>Identifies independent transactional cleanup that must not replace an active publication callback failure.</summary>
    internal const string PublicationCleanupDataKey = "StrictFfmpegAudioConverter.PublicationCleanupFailure";

    /// <summary>Identifies the exact owned output stage retained when transactional cleanup fails.</summary>
    internal const string StagedOutputPathDataKey = "StrictFfmpegAudioConverter.StagedOutputPath";

    /// <summary>Decodes a protected physical input and publishes only matching complete PCM16 WAV output.</summary>
    /// <param name="inputPath">Caller-owned original encoded file retained through process retirement.</param>
    /// <param name="outputStem">The planned file-name stem.</param>
    /// <param name="outputDirectory">The existing destination directory.</param>
    /// <param name="sampleRate">Required authored sample rate.</param>
    /// <param name="channels">Required authored channel count.</param>
    /// <param name="formatName">The existing format label for validation diagnostics.</param>
    /// <param name="transcoder">An optional existing PCM decoder; null uses the owning FFmpeg runner.</param>
    /// <param name="cancellationToken">The caller's original conversion token.</param>
    /// <returns>The original success or ordinary failure result after publication.</returns>
    /// <remarks>A failed process or output-stage retirement propagates with its retained owner instead of a result.</remarks>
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

    /// <summary>Stages borrowed encoded bytes and retains the exact private file until conversion retirement.</summary>
    /// <param name="data">Borrowed encoded input, unchanged by conversion.</param>
    /// <param name="stagedExtension">A safe existing decoder-specific extension.</param>
    /// <param name="outputStem">The planned output file-name stem.</param>
    /// <param name="outputDirectory">The destination containing the private input and output stage.</param>
    /// <param name="sampleRate">Required authored PCM sample rate.</param>
    /// <param name="channels">Required authored channel count.</param>
    /// <param name="formatName">The existing validation diagnostic label.</param>
    /// <param name="transcoder">The optional PCM decoder, or the owning FFmpeg runner.</param>
    /// <param name="cancellationToken">The original preparation, conversion and publication token.</param>
    /// <returns>The original success or ordinary failure result after private-input cleanup.</returns>
    /// <exception cref="ArgumentException">The staged extension is unsafe.</exception>
    /// <exception cref="OperationCanceledException">Caller cancellation propagates after ordered cleanup.</exception>
    /// <remarks>Marked failed retirement retains output stage then input; callers must retire that owner before their source lease.</remarks>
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
        catch (Exception ex) when (ex is not OperationCanceledException && ex.Data[PublicationCleanupDataKey] is null
                                   && !AudioProcessRetirement.HasRetirement(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        catch (Exception failure)
        {
            if (stagedInputPath is not null && AudioProcessRetirement.RetainPrerequisite(failure,
                    new TransactionalTemporaryFile(stagedInputPath)))
            {
                failure.Data["StrictFfmpegAudioConverter.PreparedInputPath"] = stagedInputPath;
                stagedInputPath = null;
            }
            throw;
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
    /// <param name="transcoder">The existing optional final PCM decoder seam; null uses the owning FFmpeg runner.</param>
    /// <param name="cancellationToken">The caller's original preparation and decoder token.</param>
    /// <returns>The existing skipped, successful or ordinary staging/decoder/output failure result.</returns>
    /// <exception cref="IOException">An original source read, extent query or cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original cancellation propagates, including its token.</exception>
    /// <remarks>One Shared private process input replaces the encoded array. Its original cursor closes before decoding;
    /// the private input remains retained through decoding, bounded alias checks and output publication. Existing
    /// prepared byte APIs retain their decoding and publication policy. This synchronous decoder seam is for background workers/CLI;
    /// async input/retirement continuations never capture a UI context. Cleanup is attempted once, with independent
    /// failures retained in Data["StrictFfmpegAudioConverter.InputCleanupFailure"] for thrown source/cancellation errors.
    /// After an ordinary result, independent retirement failure is traced without changing an already published result,
    /// retaining the existing byte converter's best-effort input-cleanup boundary. A publication callback failure
    /// carrying <see cref="PublicationCleanupDataKey"/> remains an exception after input retirement. A marked process or
    /// output-stage failure retains the prepared file behind that owner until explicit retirement succeeds.</remarks>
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
                if (error is not OperationCanceledException && error.Data[PublicationCleanupDataKey] is null
                    && cancellationToken.IsCancellationRequested)
                {
                    failure = AudioProcessRetirement.TranslateCancellation(error, cancellationToken,
                        "Compressed audio conversion was canceled.");
                }
                propagateFailure = failure is OperationCanceledException || failure.Data[PublicationCleanupDataKey] is not null
                                   || AudioProcessRetirement.HasRetirement(failure);
                result = new AudioConvertResult { ErrorMessage = error.Message };
            }
        }
        if (prepared != null && failure is not null && AudioProcessRetirement.RetainPrerequisite(failure, prepared))
        {
            failure.Data["StrictFfmpegAudioConverter.PreparedInputPath"] = prepared.Path;
            prepared = null;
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

    /// <summary>Keeps the existing authored-layout diagnostic when delegating strict publication.</summary>
    /// <param name="inputPath">The protected prepared input retained by the caller.</param>
    /// <param name="outputStem">The original planned output stem.</param>
    /// <param name="outputDirectory">The caller's existing output directory.</param>
    /// <param name="sampleRate">The authored PCM sample rate required at publication.</param>
    /// <param name="channels">The authored channel count required at publication.</param>
    /// <param name="formatName">The original diagnostic format label.</param>
    /// <param name="transcoder">The existing PCM decoder callback.</param>
    /// <param name="cancellationToken">The original conversion token.</param>
    /// <returns>The existing successful or ordinary failed conversion result.</returns>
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
        return ConvertValidatedInput(inputPath, outputStem, outputDirectory, sampleRate, channels, transcoder,
            $"ffmpeg produced no playable PCM16 WAV with the authored {formatName} audio layout", cancellationToken);
    }

    /// <summary>Publishes only matching complete PCM16 output while preserving the route's invalid-output diagnostic.</summary>
    /// <param name="inputPath">The protected prepared input retained until decoding and publication complete.</param>
    /// <param name="outputStem">The caller's unchanged output stem.</param>
    /// <param name="outputDirectory">The existing destination directory.</param>
    /// <param name="sampleRate">The required decoded sample rate.</param>
    /// <param name="channels">The required decoded channel count.</param>
    /// <param name="transcoder">The synchronous decoder whose owning process completion precedes publication.</param>
    /// <param name="invalidOutputMessage">The original route's message for absent or mismatched PCM output.</param>
    /// <param name="cancellationToken">Cancels decoding, bounded validation and transactional publication.</param>
    /// <returns>One successful WAV or an ordinary failure preserving the previous final output.</returns>
    /// <exception cref="OperationCanceledException">Cancellation propagates without publishing staged output.</exception>
    /// <remarks>If output cleanup replaces a decoder, validation or cancellation exception during transaction unwinding,
    /// the original callback exception propagates with the independent cleanup and exact output stage under
    /// <see cref="PublicationCleanupDataKey"/> and <see cref="StagedOutputPathDataKey"/>. Callers must preserve
    /// these diagnostics rather than normalizing the failure into a result. Existing caller-cancellation precedence
    /// is retained; a concurrent ordinary callback error becomes the inner exception of cancellation. Marked process
    /// failure retains the exact stage and original exception until its upstream owner drains.</remarks>
    internal static AudioConvertResult ConvertValidatedInput(
        string inputPath,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        int channels,
        AudioPcmTranscoder transcoder,
        string invalidOutputMessage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            Exception? callbackFailure = null;
            string? retainedOutputPath = null;
            try
            {
                TransactionalOutputFile.WriteTransactionallyOwned(outputPath, [inputPath], stagedOutputPath =>
                {
                    retainedOutputPath = stagedOutputPath;
                    try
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
                            throw new InvalidDataException(invalidOutputMessage);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    catch (Exception primary)
                    {
                        if (AudioProcessRetirement.HasRetirement(primary))
                        {
                            primary.Data[StagedOutputPathDataKey] = stagedOutputPath;
                        }
                        if (primary is not OperationCanceledException && cancellationToken.IsCancellationRequested)
                        {
                            var canceled = AudioProcessRetirement.TranslateCancellation(primary, cancellationToken);
                            callbackFailure = canceled;
                            throw canceled;
                        }
                        callbackFailure = primary;
                        throw;
                    }
                }, cancellationToken);
            }
            catch (Exception cleanup) when (callbackFailure is not null && !ReferenceEquals(callbackFailure, cleanup))
            {
                var previous = callbackFailure.Data[PublicationCleanupDataKey] as Exception;
                callbackFailure.Data[PublicationCleanupDataKey] = previous is null
                    ? cleanup
                    : new AggregateException(previous, cleanup);
                callbackFailure.Data[StagedOutputPathDataKey] = retainedOutputPath;
                if (cleanup.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable retirement)
                {
                    callbackFailure.Data[StreamingMediaProcess.RetirementDataKey] = retirement;
                }
                ExceptionDispatchInfo.Capture(callbackFailure).Throw();
            }
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex.Data[PublicationCleanupDataKey] is null
                                   && !AudioProcessRetirement.HasRetirement(ex))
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

    /// <summary>Runs the existing mobile decode policy through the shared owned-process lifecycle.</summary>
    /// <param name="inputPath">The exact admitted and retained mobile payload path.</param>
    /// <param name="outputPath">The caller-owned staged WAV path.</param>
    /// <param name="formatName">The original OGG, AMR or MP3 label used in timeout diagnostics.</param>
    /// <param name="error">The unchanged mobile decoder or timeout diagnostic when execution fails.</param>
    /// <param name="findFfmpeg">Optional discovery seam; callers may retain their already resolved executable.</param>
    /// <param name="runProcess">Optional owning process seam whose task includes child and diagnostic-pipe retirement.</param>
    /// <param name="createDeadline">Optional factory transferring one deadline source to this runner; null uses 120 seconds.</param>
    /// <param name="cancellationToken">The caller's token, preserved after linked cancellation and process-task completion.</param>
    /// <returns>True for exit zero; the existing publication gate separately rejects absent or invalid output.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation propagates with its original token.</exception>
    /// <remarks>The deadline starts immediately before process execution and is separate from completion grace.
    /// Shared confirms retirement of assigned Windows job processes; launch-to-assignment children and non-Windows
    /// exited-parent orphans remain unsupported. Failed cleanup retains the owner and caller input/output prerequisites.
    /// No codec interpretation or playback policy is selected here.</remarks>
    internal static bool RunMobileFfmpeg(
        string inputPath,
        string outputPath,
        string formatName,
        out string error,
        Func<CancellationToken, string?>? findFfmpeg = null,
        Func<ProcessStartInfo, CancellationToken, Task<AudioProcessResult>>? runProcess = null,
        Func<CancellationTokenSource>? createDeadline = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(formatName);
        return RunFfmpegCore(inputPath, outputPath, true, out error, formatName,
            findFfmpeg ?? SfdConverter.FindFfmpeg, runProcess ?? RunAudioProcess,
            createDeadline ?? CreateMobileDeadline, cancellationToken);
    }

    /// <summary>Retains the existing nonmobile decoder policy without introducing a whole-run deadline.</summary>
    /// <param name="inputPath">The existing protected encoded input.</param>
    /// <param name="outputPath">The existing staged output.</param>
    /// <param name="failOnDecodeError">The original decoder-error policy.</param>
    /// <param name="error">The existing FFmpeg diagnostic on failure.</param>
    /// <param name="cancellationToken">The original conversion token.</param>
    /// <returns>The unchanged exit-code and output-existence result.</returns>
    private static bool RunFfmpegCore(
        string inputPath,
        string outputPath,
        bool failOnDecodeError,
        out string error,
        CancellationToken cancellationToken)
    {
        return RunFfmpegCore(inputPath, outputPath, failOnDecodeError, out error, null,
            SfdConverter.FindFfmpeg, RunAudioProcess, null, cancellationToken);
    }

    /// <summary>Shares owning process execution while retaining mobile diagnostics and ordinary conversion results.</summary>
    /// <param name="inputPath">The exact retained encoded input path.</param>
    /// <param name="outputPath">The staged output path.</param>
    /// <param name="failOnDecodeError">The existing FFmpeg decoder-error policy.</param>
    /// <param name="error">The applicable route's original diagnostic.</param>
    /// <param name="mobileFormatName">The mobile diagnostic label, or null for ordinary conversion.</param>
    /// <param name="findFfmpeg">The existing or injected executable resolver.</param>
    /// <param name="runProcess">The owning process task, including child and pipe retirement.</param>
    /// <param name="createDeadline">The owning mobile deadline factory, or null for ordinary conversion.</param>
    /// <param name="cancellationToken">Caller cancellation, kept separate from the mobile deadline.</param>
    /// <returns>The applicable exit-code/output result after the process task completes.</returns>
    /// <exception cref="OperationCanceledException">Caller or independent cancellation propagates after process-task completion.</exception>
    private static bool RunFfmpegCore(
        string inputPath,
        string outputPath,
        bool failOnDecodeError,
        out string error,
        string? mobileFormatName,
        Func<CancellationToken, string?> findFfmpeg,
        Func<ProcessStartInfo, CancellationToken, Task<AudioProcessResult>> runProcess,
        Func<CancellationTokenSource>? createDeadline,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = findFfmpeg(cancellationToken);
        if (ffmpeg == null)
        {
            error = "ffmpeg not found on PATH";
            return false;
        }

        var startInfo = CreateStartInfo(ffmpeg, inputPath, outputPath, failOnDecodeError);
        using var deadline = createDeadline?.Invoke();
        using var linked = deadline is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var processToken = linked?.Token ?? cancellationToken;
        try
        {
            var result = runProcess(startInfo, processToken).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline?.IsCancellationRequested == true)
            {
                error = $"ffmpeg timed out decoding {mobileFormatName}";
                return false;
            }
            if (result.ExitCode == 0 && (mobileFormatName is not null || File.Exists(outputPath)))
            {
                error = "";
                return true;
            }

            if (!string.IsNullOrWhiteSpace(result.StandardError))
            {
                error = result.StandardError.Trim();
            }
            else if (mobileFormatName is not null)
            {
                error = "ffmpeg decoding failed";
            }
            else
            {
                error = $"ffmpeg exited with code {result.ExitCode}";
            }
            return false;
        }
        catch (OperationCanceledException failure) when (deadline is not null && cancellationToken.IsCancellationRequested)
        {
            throw AudioProcessRetirement.TranslateCancellation(failure, cancellationToken);
        }
        catch (OperationCanceledException failure) when (deadline?.IsCancellationRequested == true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw AudioProcessRetirement.TranslateCancellation(failure, cancellationToken);
            }
            if (AudioProcessRetirement.HasRetirement(failure))
            {
                var retained = new TimeoutException($"ffmpeg timed out decoding {mobileFormatName}", failure);
                foreach (var key in failure.Data.Keys)
                {
                    retained.Data[key] = failure.Data[key];
                }
                throw retained;
            }
            error = $"ffmpeg timed out decoding {mobileFormatName}";
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !AudioProcessRetirement.HasRetirement(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Adapts the shared owning audio runner without changing exit-code interpretation.</summary>
    /// <param name="startInfo">The existing literal FFmpeg process configuration.</param>
    /// <param name="cancellationToken">The original or linked mobile execution token.</param>
    /// <returns>The original audio result after ordered process retirement, or a failure with retained ownership.</returns>
    private static Task<AudioProcessResult> RunAudioProcess(ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        return AudioProcessRunner.RunOwnedAsync(startInfo, cancellationToken);
    }

    /// <summary>Creates one owned deadline source with the existing mobile decoder's two-minute limit.</summary>
    /// <returns>A deadline source disposed only after the process task and its bounded cleanup attempts complete.</returns>
    private static CancellationTokenSource CreateMobileDeadline()
    {
        return new CancellationTokenSource(MobileDecodeTimeoutMilliseconds);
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
