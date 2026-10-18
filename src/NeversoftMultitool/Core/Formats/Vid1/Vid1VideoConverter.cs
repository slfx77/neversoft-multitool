using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

public static class Vid1VideoConverter
{
    private const string MissingMp4Error =
        "VID1 native decode completed successfully but did not produce a non-empty regular MP4 file.";

    /// <summary>Inspects the existing complete VID1 video census without requesting cancellation.</summary>
    /// <param name="inputPath">The original physical file whose name selects existing variant rules.</param>
    /// <returns>Validated video metadata, or null for the original malformed or unreadable input cases.</returns>
    public static Vid1VideoProbeResult? Probe(string inputPath)
        => Probe(inputPath, CancellationToken.None);

    /// <summary>Inspects VID1 video and optional audio metadata using the caller's cancellation.</summary>
    /// <param name="inputPath">The original physical file whose name selects existing variant rules.</param>
    /// <param name="cancellationToken">Cancels before opening and between bounded video and audio scan steps.</param>
    /// <returns>Validated video metadata, or null for the original malformed or unreadable input cases.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels admission or either metadata scan.</exception>
    public static Vid1VideoProbeResult? Probe(string inputPath, CancellationToken cancellationToken)
    {
        return TryProbe(inputPath, out var probe, out _, cancellationToken)
            ? probe
            : null;
    }

    public static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4(
            inputPath,
            outputDir,
            () => SfdConverter.FindFfmpeg(cancellationToken),
            RunNativeDecodePipeline,
            progress,
            null,
            cancellationToken);
    }

    internal static SfdConvertResult ConvertToMp4WithStem(
        string inputPath,
        string outputDir,
        string outputStem,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4(
            inputPath,
            outputDir,
            () => SfdConverter.FindFfmpeg(cancellationToken),
            RunNativeDecodePipeline,
            progress,
            outputStem,
            cancellationToken);
    }

    /// <summary>Converts a retained indexed input while preserving staged publication and every available audio track.</summary>
    /// <param name="inputPath">The original source path, also used for variant and audio-track naming.</param>
    /// <param name="outputDir">The destination directory.</param>
    /// <param name="findFfmpeg">Resolves the existing encoder executable.</param>
    /// <param name="runNativeDecodePipeline">Consumes indexed frames and retains its input lease through encoder retirement.</param>
    /// <param name="progress">Receives the existing preparation, frame-write and completion milestones.</param>
    /// <param name="outputStem">Optional validated output stem; it does not change source identity.</param>
    /// <param name="cancellationToken">Cancels indexing, audio extraction, frame decoding and encoding.</param>
    /// <returns>The existing staged-output result; failed process retirement escapes with its retry owner.</returns>
    internal static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        Func<string?> findFfmpeg,
        NativeDecodePipelineRunner runNativeDecodePipeline,
        IProgress<double>? progress = null,
        string? outputStem = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(findFfmpeg);
        ArgumentNullException.ThrowIfNull(runNativeDecodePipeline);
        MediaInputOwner? inputOwner = null;
        MediaInputLease? pipelineLease = null;
        var retainResources = false;
        string? stagedOutputPath = null;
        string? tempDir = null;
        try
        {
            var input = File.OpenRead(inputPath);
            inputOwner = new MediaInputOwner(input);
            var file = Vid1VideoStream.OpenForVideoConversion(input, Path.GetFileName(inputPath), cancellationToken);
            var ffmpeg = findFfmpeg();
            if (ffmpeg == null)
            {
                return new SfdConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
            }
            if (outputStem != null && !VideoOutputStemPlanner.IsSafeOutputStem(outputStem))
            {
                return new SfdConvertResult { ErrorMessage = "Output stem must be a safe file-name stem." };
            }

            Directory.CreateDirectory(outputDir);
            var stem = Path.GetFileNameWithoutExtension(inputPath);
            var outputPath = Path.Combine(outputDir, (outputStem ?? stem) + ".mp4");
            stagedOutputPath = Path.Combine(outputDir, $".{Guid.NewGuid():N}.tmp.mp4");
            tempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Vid1Video", Guid.NewGuid().ToString("N"));
            var tempAudioDir = Path.Combine(tempDir, "audio");
            Directory.CreateDirectory(tempAudioDir);
            progress?.Report(0.05);

            // Every dubbed-language track keeps its original name and order in the muxed MP4.
            // The retained read-only source prevents replacement while the audio adapter opens its own cursor.
            var audioResult = Vid1AudioExtractor.ConvertToWav(inputPath, tempAudioDir,
                trackIndex: null, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var audioPaths = new List<string>();
            if (audioResult.Success)
            {
                for (var trackIndex = 0; trackIndex < audioResult.SamplesWritten; trackIndex++)
                {
                    var trackPath = Path.Combine(tempAudioDir, Vid1AudioExtractor.GetTrackFileName(stem, trackIndex));
                    if (File.Exists(trackPath))
                    {
                        audioPaths.Add(trackPath);
                    }
                }
            }

            progress?.Report(0.10);
            pipelineLease = inputOwner.AcquireLease();
            if (!runNativeDecodePipeline(ffmpeg, file, pipelineLease, audioPaths, stagedOutputPath,
                    progress, cancellationToken, out var error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsNonEmptyRegularFile(stagedOutputPath))
            {
                return new SfdConvertResult { ErrorMessage = MissingMp4Error };
            }
            progress?.Report(1.0);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedOutputPath, outputPath, true);
            return new SfdConvertResult { Success = true, OutputPath = outputPath };
        }
        catch (Exception failure) when (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable)
        {
            // The process retains the lease and retry handle. Its stage and audio inputs must remain available.
            retainResources = true;
            failure.Data["Vid1VideoConverter.StagedOutputPath"] = stagedOutputPath;
            failure.Data["Vid1VideoConverter.ScratchDirectory"] = tempDir;
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (Exception ex)
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            if (!retainResources && pipelineLease is not null)
            {
                pipelineLease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            if (inputOwner is not null)
            {
                RetireNativeEncoderAsync(encoder: null, inputOwner, failure: null).GetAwaiter().GetResult();
            }
            if (!retainResources)
            {
                if (stagedOutputPath is not null)
                {
                    TryDeleteStagedOutput(stagedOutputPath);
                }
                TryDeleteDirectory(tempDir);
            }
        }
    }

    /// <summary>Exports numbered PNG frames through the existing deterministic video and encoder route.</summary>
    /// <param name="inputPath">The original physical VID1 file retained through export.</param>
    /// <param name="outputDir">The existing numbered-frame destination.</param>
    /// <param name="cancellationToken">Cancels metadata admission and the existing encoder execution.</param>
    /// <returns>The original conversion result, preserving malformed-input and encoder diagnostics.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels admission or export.</exception>
    public static SfdConvertResult DecodeFrames(
        string inputPath,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryProbe(inputPath, out _, out var error, cancellationToken))
        {
            return new SfdConvertResult { ErrorMessage = error };
        }

        var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
        if (ffmpeg == null)
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
        }

        Directory.CreateDirectory(outputDir);
        var tempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Vid1Video", Guid.NewGuid().ToString("N"));
        var tempVideoPath = Path.Combine(tempDir, Path.GetFileNameWithoutExtension(inputPath) + ".m4v");

        try
        {
            Directory.CreateDirectory(tempDir);
            if (!TryWriteDeterministicVideoStream(inputPath, tempVideoPath, out error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            var framePattern = Path.Combine(outputDir, $"{Path.GetFileNameWithoutExtension(inputPath)}_%04d.png");
            // -fps_mode passthrough writes one PNG per decoded frame, dropping and
            // duplicating none. It replaced -vsync 0, which ffmpeg 9 removed
            // outright ("Unrecognized option 'vsync'"); ffmpeg 5 is the minimum.
            var arguments =
                $"-y -err_detect ignore_err -i \"{tempVideoPath}\" -fps_mode passthrough \"{framePattern}\"";

            if (!TryRunProcess(ffmpeg, arguments, out _, out error, cancellationToken))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            return new SfdConvertResult { Success = true, OutputPath = outputDir };
        }
        finally
        {
            TryDeleteFile(tempVideoPath);
            TryDeleteDirectory(tempDir);
        }
    }

    /// <summary>Exports native RGB presentation frames while retaining the indexed source through encoder retirement.</summary>
    /// <param name="inputPath">The original video path and output basename.</param>
    /// <param name="outputDir">The directory retaining completed PNGs, including partial exports on failure.</param>
    /// <param name="cancellationToken">Cancels input reads, macroblocks and encoder writes.</param>
    /// <returns>The existing export result; failed retirement escapes with the retained process owner.</returns>
    internal static SfdConvertResult DecodeNativeFrames(
        string inputPath,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MediaInputOwner? inputOwner = null;
        MediaInputLease? pipelineLease = null;
        var retainResources = false;
        try
        {
            var input = File.OpenRead(inputPath);
            inputOwner = new MediaInputOwner(input);
            var file = Vid1VideoStream.OpenForVideoConversion(input, Path.GetFileName(inputPath), cancellationToken);
            var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
            if (ffmpeg == null)
            {
                return new SfdConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
            }
            Directory.CreateDirectory(outputDir);
            var framePattern = Path.Combine(outputDir, $"{Path.GetFileNameWithoutExtension(inputPath)}_%04d.png");
            pipelineLease = inputOwner.AcquireLease();
            if (!RunNativeFrameExport(ffmpeg, file, pipelineLease, framePattern, cancellationToken, out var error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new SfdConvertResult { Success = true, OutputPath = outputDir };
        }
        catch (Exception failure) when (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable)
        {
            retainResources = true;
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (Exception ex)
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            if (!retainResources && pipelineLease is not null)
            {
                pipelineLease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            if (inputOwner is not null)
            {
                RetireNativeEncoderAsync(encoder: null, inputOwner, failure: null).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>Probes video metadata through bounded header reads and keeps the existing audio validation policy.</summary>
    /// <param name="inputPath">The original input path and filename variant identity.</param>
    /// <param name="probe">Receives the original dimensions, duration and first available audio metadata.</param>
    /// <param name="error">Receives an input or video-parser failure, without promoting unavailable audio into a video failure.</param>
    /// <returns>Whether the complete indexed video census is valid.</returns>
    internal static bool TryProbe(string inputPath, out Vid1VideoProbeResult? probe, out string error)
        => TryProbe(inputPath, out probe, out error, CancellationToken.None);

    /// <summary>Owns the physical cursor while preserving the existing best-effort input boundary.</summary>
    /// <param name="inputPath">The original file whose leaf name selects existing VID1 variants.</param>
    /// <param name="probe">Receives validated video metadata when admission succeeds.</param>
    /// <param name="error">Receives the original input or parser failure without masking caller cancellation.</param>
    /// <param name="cancellationToken">Cancels before opening and throughout metadata indexing.</param>
    /// <returns>Whether the complete indexed video census is valid.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels opening or either scan.</exception>
    internal static bool TryProbe(string inputPath, out Vid1VideoProbeResult? probe, out string error,
        CancellationToken cancellationToken)
    {
        probe = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = File.OpenRead(inputPath);
            return TryProbe(input, Path.GetFileName(inputPath), out probe, out error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Inspects the same complete video and optional-audio census using a borrowed source cursor.</summary>
    /// <param name="input">The caller-owned readable, seekable stream protected from concurrent access and mutation.</param>
    /// <param name="sourceName">The original filename used by existing variant rules; null retains unknown-name behavior.</param>
    /// <param name="probe">Receives validated video metadata when admission succeeds.</param>
    /// <param name="error">Receives the existing parser diagnostic, except when caller cancellation propagates.</param>
    /// <param name="cancellationToken">Cancels before source access and between bounded video and audio scan steps.</param>
    /// <returns>Whether the complete indexed video census is valid, without disposing the borrowed stream.</returns>
    /// <remarks>The cursor position may change. Unavailable optional audio does not reject otherwise valid video.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancels admission or either scan.</exception>
    internal static bool TryProbe(Stream input, string? sourceName, out Vid1VideoProbeResult? probe, out string error,
        CancellationToken cancellationToken)
    {
        probe = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Vid1VideoStream.OpenForVideoConversion(input, sourceName, cancellationToken);
            Vid1AudioExtractor.TryProbeTracks(input, out var audioProbes, out _, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var audioProbe = audioProbes.Count > 0 ? audioProbes[0] : null;
            var header = file.Header;
            var frameRate = header.FrameRateNumerator / (double)header.FrameRateDenominator;
            probe = new Vid1VideoProbeResult
            {
                Duration = TimeSpan.FromSeconds(header.FrameCount / frameRate),
                Width = header.Width,
                Height = header.Height,
                FrameCount = header.FrameCount,
                FrameRate = frameRate,
                Variant = file.Variant,
                FileSize = input.Length,
                HasAudio = audioProbe != null,
                AudioSampleRate = audioProbe?.SampleRate ?? 0,
                AudioChannels = audioProbe?.Channels ?? 0
            };
            error = "";
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = failure.Message;
            return false;
        }
    }

    internal static bool TryWriteDeterministicVideoStream(string inputPath, string outputPath, out string error)
    {
        error = "";

        if (!Vid1VideoFile.TryParse(inputPath, out var file, out error))
        {
            return false;
        }

        var ffmpeg = SfdConverter.FindFfmpeg();
        if (ffmpeg == null)
        {
            error = "ffmpeg not found on PATH";
            return false;
        }

        if (!Vid1VideoRebuilder.TryBuildPrefix(ffmpeg, file!.Width, file.Height, file.FrameRate, out var prefix,
                out error))
        {
            return false;
        }

        var candidate = Vid1VideoRebuilder.BuildDeterministicCandidateStream(prefix, file);
        if (candidate.Length == 0)
        {
            error = "VID1 rebuilder did not emit any video data";
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllBytes(outputPath, candidate);
        return true;
    }

    /// <summary>Runs a file-based conversion with Shared pipe draining, bounded diagnostics and cancellation.</summary>
    /// <param name="fileName">The executable selected by the existing format adapter.</param>
    /// <param name="arguments">Existing command-line arguments, passed without reinterpretation.</param>
    /// <param name="stderr">Bounded completed diagnostic output, or empty when execution fails.</param>
    /// <param name="error">The existing exit, cancellation or completion-timeout message.</param>
    /// <param name="cancellationToken">Cancels the owned process and its diagnostic read.</param>
    /// <returns>True only for exit code zero after output completion.</returns>
    /// <remarks>This synchronous adapter runs on the conversion worker or CLI, never the UI dispatcher.</remarks>
    internal static bool TryRunProcess(
        string fileName,
        string arguments,
        out string stderr,
        out string error,
        CancellationToken cancellationToken = default)
    {
        stderr = "";
        error = "";

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var result = MediaProcessRunner.RunAsync(startInfo, cancellationToken: cancellationToken)
                .GetAwaiter().GetResult();
            stderr = result.StandardError;
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode == 0)
            {
                return true;
            }

            error = string.IsNullOrWhiteSpace(stderr)
                ? $"{Path.GetFileName(fileName)} exited with code {result.ExitCode}"
                : stderr.Trim();
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = "Cancelled";
            return false;
        }
        catch (TimeoutException)
        {
            error = $"{Path.GetFileName(fileName)} timed out";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Runs the native MP4 encoder with the original track mapping and a retained input lease.</summary>
    /// <param name="ffmpegPath">The resolved encoder.</param>
    /// <param name="file">Indexed compressed frames over the retained source.</param>
    /// <param name="inputOwner">The lease transferred to the shared process owner.</param>
    /// <param name="audioPaths">All available language WAVs, in original track order.</param>
    /// <param name="outputPath">The private MP4 stage promoted only after success.</param>
    /// <param name="progress">The original frame-write progress sink.</param>
    /// <param name="cancellationToken">Cancels frame production and encoding.</param>
    /// <param name="error">The original result diagnostic, unless retirement must be retried.</param>
    /// <returns>Whether the process and producer completed successfully and retired.</returns>
    private static bool RunNativeDecodePipeline(string ffmpegPath, Vid1VideoStream file, IAsyncDisposable inputOwner,
        List<string> audioPaths, string outputPath, IProgress<double>? progress,
        CancellationToken cancellationToken, out string error)
    {
        return TryRunNativeEncoder(ffmpegPath, BuildNativeDecodeArguments(file.Header, audioPaths, outputPath),
            file, inputOwner, allowEarlyPipeClose: true, progress, TimeSpan.FromSeconds(60),
            "native decode failed", cancellationToken, out error);
    }

    /// <summary>Runs the native PNG exporter while preserving partial outputs and one PNG per presentation frame.</summary>
    /// <param name="ffmpegPath">The resolved encoder.</param>
    /// <param name="file">Indexed compressed frames over the retained source.</param>
    /// <param name="inputOwner">The lease transferred to the shared process owner.</param>
    /// <param name="framePattern">The original numbered PNG output pattern.</param>
    /// <param name="cancellationToken">Cancels frame production and encoding.</param>
    /// <param name="error">The original result diagnostic, unless retirement must be retried.</param>
    /// <returns>Whether the complete export and process retirement succeeded.</returns>
    private static bool RunNativeFrameExport(string ffmpegPath, Vid1VideoStream file, IAsyncDisposable inputOwner,
        string framePattern, CancellationToken cancellationToken, out string error)
    {
        return TryRunNativeEncoder(ffmpegPath, BuildNativeFrameExportArguments(file.Header, framePattern),
            file, inputOwner, allowEarlyPipeClose: false, progress: null, TimeSpan.FromSeconds(120),
            "native frame export failed", cancellationToken, out error);
    }

    /// <summary>Adapts the shared asynchronous process owner to the existing synchronous conversion result.</summary>
    /// <param name="ffmpegPath">The resolved encoder.</param>
    /// <param name="arguments">Literal native encoder options.</param>
    /// <param name="file">The borrowed indexed input.</param>
    /// <param name="inputOwner">The input lease retained through all process callbacks.</param>
    /// <param name="allowEarlyPipeClose">Whether successful early MP4 completion may close stdin.</param>
    /// <param name="progress">Optional frame-write progress.</param>
    /// <param name="completionGrace">The existing post-production completion deadline.</param>
    /// <param name="failurePrefix">The existing native decode or export failure label.</param>
    /// <param name="cancellationToken">Caller cancellation, preserved by the shared owner.</param>
    /// <param name="error">The result diagnostic for failures whose resources retired.</param>
    /// <returns>True after successful encoding and complete retirement.</returns>
    private static bool TryRunNativeEncoder(string ffmpegPath, IReadOnlyList<string> arguments,
        Vid1VideoStream file, IAsyncDisposable inputOwner, bool allowEarlyPipeClose, IProgress<double>? progress,
        TimeSpan completionGrace, string failurePrefix, CancellationToken cancellationToken, out string error)
    {
        error = "";
        try
        {
            RunNativeEncoderAsync(ffmpegPath, arguments, file, inputOwner, allowEarlyPipeClose, progress,
                completionGrace, failurePrefix, cancellationToken).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception failure) when (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = "Cancelled";
            return false;
        }
        catch (TimeoutException)
        {
            error = "ffmpeg timed out";
            return false;
        }
        catch (Exception failure)
        {
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Streams native frames to the shared encoder owner and drains its bounded output before releasing the source.</summary>
    /// <param name="ffmpegPath">The resolved encoder.</param>
    /// <param name="arguments">Literal process arguments.</param>
    /// <param name="file">The indexed source borrowed by the producer until it retires.</param>
    /// <param name="inputOwner">The input lease transferred to the shared process owner.</param>
    /// <param name="allowEarlyPipeClose">MP4's existing shortest-track pipe policy.</param>
    /// <param name="progress">Optional frame-write progress sink.</param>
    /// <param name="completionGrace">The existing deadline after producer EOF or child exit.</param>
    /// <param name="failurePrefix">The original label for producer failures.</param>
    /// <param name="cancellationToken">Cancels production, output consumption and process completion.</param>
    /// <returns>Completion after the producer, child process, diagnostic/output drains and input lease retire.</returns>
    private static async Task RunNativeEncoderAsync(string ffmpegPath, IReadOnlyList<string> arguments,
        Vid1VideoStream file, IAsyncDisposable inputOwner, bool allowEarlyPipeClose, IProgress<double>? progress,
        TimeSpan completionGrace, string failurePrefix, CancellationToken cancellationToken)
    {
        StreamingMediaProcess? encoder = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            var frameLimit = GetDebugFrameLimit(file.Header.FrameCount);
            encoder = await StreamingMediaProcess.StartAsync(startInfo,
                options: new StreamingMediaProcessOptions(completionGrace: completionGrace, diagnosticName: "ffmpeg"),
                inputOwner: inputOwner, cancellationToken: cancellationToken,
                produceStandardInput: async (stdin, token) =>
                {
                    try
                    {
                        await PipeNativeFramesAsync(stdin, file, frameLimit, allowEarlyPipeClose, progress, token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception failure)
                    {
                        throw new InvalidDataException($"{failurePrefix}: {failure.Message}", failure);
                    }
                }).ConfigureAwait(false);
            var outputBuffer = new byte[4096];
            while (await encoder.StandardOutput.ReadAsync(outputBuffer, cancellationToken).ConfigureAwait(false) != 0)
            {
                // These encoders write files. Unexpected stdout is drained, never retained or treated as output media.
            }
            await encoder.CompleteAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            await RetireNativeEncoderAsync(encoder, inputOwner, failure).ConfigureAwait(false);
            throw;
        }
        await RetireNativeEncoderAsync(encoder, inputOwner, failure: null).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Preserves a retryable shared owner if process or input retirement cannot finish.</summary>
    /// <param name="encoder">The successfully published process owner, if launch completed.</param>
    /// <param name="inputOwner">The lease still owned by this adapter if launch failed before ownership transfer.</param>
    /// <param name="failure">The original conversion failure, whose identity and cleanup data are retained.</param>
    /// <returns>Completion only after retirement; failures carry the exact owner needed for retry.</returns>
    private static async Task RetireNativeEncoderAsync(StreamingMediaProcess? encoder,
        IAsyncDisposable inputOwner, Exception? failure)
    {
        // Synchronous conversion callers may own a UI context; invoke yielding prerequisite disposal off that context.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var retirement = encoder ?? failure?.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable
            ?? inputOwner;
        try
        {
            await retirement.DisposeAsync().ConfigureAwait(false);
            failure?.Data.Remove(StreamingMediaProcess.RetirementDataKey);
            failure?.Data.Remove("StreamingMediaProcess.CleanupFailure");
        }
        catch (Exception cleanup)
        {
            var error = failure ?? cleanup;
            error.Data[StreamingMediaProcess.RetirementDataKey] = retirement;
            if (failure is not null)
            {
                error.Data["StreamingMediaProcess.CleanupFailure"] = cleanup;
            }
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    /// <summary>Builds the original native MP4 encoder arguments as literal process arguments.</summary>
    /// <param name="header">Original coded dimensions and rational frame rate.</param>
    /// <param name="audioPaths">Every successfully extracted language track in original order.</param>
    /// <param name="outputPath">The private staged MP4 destination.</param>
    /// <returns>The unchanged RGB24, H.264, AAC and stream-mapping options.</returns>
    internal static IReadOnlyList<string> BuildNativeDecodeArguments(Vid1VideoHeader header,
        IReadOnlyList<string> audioPaths, string outputPath)
    {
        var arguments = BuildNativeVideoInputArguments(header);
        foreach (var audioPath in audioPaths)
        {
            arguments.AddRange(["-i", audioPath]);
        }
        if (audioPaths.Count > 0)
        {
            arguments.AddRange(["-map", "0:v:0"]);
            for (var index = 1; index <= audioPaths.Count; index++)
            {
                arguments.AddRange(["-map", string.Create(CultureInfo.InvariantCulture, $"{index}:a:0")]);
            }
        }
        arguments.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "23",
            "-pix_fmt", "yuv420p", "-movflags", "+faststart"]);
        if (audioPaths.Count > 0)
        {
            arguments.AddRange(["-c:a", "aac", "-b:a", "192k"]);
            for (var index = 0; index < audioPaths.Count; index++)
            {
                arguments.AddRange([string.Create(CultureInfo.InvariantCulture, $"-metadata:s:a:{index}"),
                    string.Create(CultureInfo.InvariantCulture, $"title=Track {index + 1}")]);
            }
            arguments.Add("-shortest");
        }
        else
        {
            arguments.Add("-an");
        }
        arguments.Add(outputPath);
        return arguments;
    }

    /// <summary>Builds native RGB-to-PNG arguments without dropping or duplicating presentation frames.</summary>
    /// <param name="header">Original video dimensions and rational frame rate.</param>
    /// <param name="framePattern">The original basename and numbered PNG destination pattern.</param>
    /// <returns>The literal raw-video input and passthrough output arguments.</returns>
    internal static IReadOnlyList<string> BuildNativeFrameExportArguments(Vid1VideoHeader header, string framePattern)
    {
        var arguments = BuildNativeVideoInputArguments(header);
        arguments.AddRange(["-fps_mode", "passthrough", framePattern]);
        return arguments;
    }

    /// <summary>Preserves the native RGB24 input layout and existing two-decimal frame-rate formatting.</summary>
    /// <param name="header">The indexed source's validated video header.</param>
    /// <returns>The common literal input arguments, ready for output-specific options.</returns>
    private static List<string> BuildNativeVideoInputArguments(Vid1VideoHeader header)
    {
        var frameRate = header.FrameRateNumerator / (double)header.FrameRateDenominator;
        return ["-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s",
            string.Create(CultureInfo.InvariantCulture, $"{header.Width}x{header.Height}"), "-r",
            frameRate.ToString("F2", CultureInfo.InvariantCulture), "-i", "pipe:0"];
    }

    /// <summary>Decodes and writes successive native RGB frames with bounded packet/image storage and pipe backpressure.</summary>
    /// <param name="stdin">The borrowed encoder pipe, retained and closed by its process owner.</param>
    /// <param name="source">The retained indexed input, read only when the previous presentation frame has been written.</param>
    /// <param name="frameLimit">The existing debug limit, bounded by the complete video census.</param>
    /// <param name="allowEarlyPipeClose">Preserves MP4's successful early-close policy for the encoder's shortest-track option.</param>
    /// <param name="progress">Receives the original 0.10 to 0.95 progress range after complete frame writes.</param>
    /// <param name="cancellationToken">Cancels source reads, macroblocks and pending pipe writes.</param>
    /// <returns>Completion after the selected frame range has been written or the permitted encoder pipe closes.</returns>
    internal static async Task PipeNativeFramesAsync(Stream stdin, Vid1VideoStream source, int frameLimit,
        bool allowEarlyPipeClose, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(frameLimit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frameLimit, source.Header.FrameCount);
        cancellationToken.ThrowIfCancellationRequested();
        var provider = new Vid1PresentationFrameProvider(source.Header, source.ReadFrame);
        var rgbBuffer = new byte[checked(source.Header.Width * source.Header.Height * 3)];
        for (var index = 0; index < frameLimit; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!provider.TryDecodeNextFrame(rgbBuffer, out _, cancellationToken))
            {
                break;
            }
            try
            {
                await stdin.WriteAsync(rgbBuffer, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (allowEarlyPipeClose)
            {
                // Only the sink's broken pipe is tolerated; source and codec failures remain conversion failures.
                cancellationToken.ThrowIfCancellationRequested();
                break;
            }
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.10 + 0.85 * (index + 1) / frameLimit);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Retains the existing positive environment override without changing the source frame census.</summary>
    /// <param name="availableFrames">The complete indexed frame count.</param>
    /// <returns>The requested positive limit clamped to available frames, or the full count.</returns>
    private static int GetDebugFrameLimit(int availableFrames)
    {
        var value = Environment.GetEnvironmentVariable("VID1_MAX_FRAMES");
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var requested) ||
            requested <= 0)
        {
            return availableFrames;
        }

        return Math.Min(requested, availableFrames);
    }

    private static bool IsNonEmptyRegularFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
               && new FileInfo(path).Length > 0;
    }

    private static void TryDeleteStagedOutput(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    Directory.Delete(path, false);
                }
                else
                {
                    File.Delete(path);
                }
            }
            else if ((attributes & FileAttributes.Directory) != 0)
            {
                Directory.Delete(path, true);
            }
            else
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Staged-output cleanup must not mask the conversion result. Reparse
            // points are removed only at their root and are never followed.
        }
    }

    internal static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    /// <summary>Consumes indexed native frames while retaining the supplied lease until all encoder work retires.</summary>
    /// <param name="ffmpegPath">The resolved encoder.</param>
    /// <param name="file">Indexed frames over the protected original source.</param>
    /// <param name="inputOwner">The input lease to release on completion, or retain with failed-retirement exception data.</param>
    /// <param name="audioPaths">All available language WAVs in original order.</param>
    /// <param name="outputPath">The private staged MP4 destination.</param>
    /// <param name="progress">The original frame-write progress sink.</param>
    /// <param name="cancellationToken">Cancellation for frame production and process completion.</param>
    /// <param name="error">The conversion diagnostic after resources retire.</param>
    /// <returns>Whether native encoding completed successfully.</returns>
    internal delegate bool NativeDecodePipelineRunner(
        string ffmpegPath,
        Vid1VideoStream file,
        IAsyncDisposable inputOwner,
        List<string> audioPaths,
        string outputPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        out string error);
}
