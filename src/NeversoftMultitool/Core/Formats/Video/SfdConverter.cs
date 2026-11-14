using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Processes;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     Converts CRI Sofdec (SFD) video files to MP4 using ffmpeg.
///     SFD files are MPEG-PS containers with MPEG-1 video and ADX audio,
///     used in Dreamcast games (Spider-Man DC, THPS2 DC).
/// </summary>
public static class SfdConverter
{
    internal const string InvalidMp4OutputError =
        "ffmpeg completed successfully but did not produce a recognizable MP4 file.";

    private static string? _ffmpegPath;
    private static string? _ffprobePath;
    private static volatile bool _searched;
    private static readonly string[] StdinProbeArguments =
        ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", "-i", "-"];

    /// <summary>
    ///     Finds ffmpeg on the system PATH. Caches the result.
    /// </summary>
    public static string? FindFfmpeg()
    {
        return FindFfmpeg(CancellationToken.None);
    }

    public static string? FindFfmpeg(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_searched)
        {
            // Publish the pair only after both lookups complete. A canceled
            // cold lookup must not cache a partial result for later previews.
            var ffmpeg = ExecutablePathLocator.Find("ffmpeg", cancellationToken);
            var ffprobe = ExecutablePathLocator.Find("ffprobe", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _ffmpegPath = ffmpeg;
            _ffprobePath = ffprobe;
            _searched = true;
        }

        return _ffmpegPath;
    }

    /// <summary>
    ///     Finds ffprobe on the system PATH. Calls FindFfmpeg() if not yet searched.
    /// </summary>
    public static string? FindFfprobe()
    {
        return FindFfprobe(CancellationToken.None);
    }

    public static string? FindFfprobe(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_searched)
        {
            FindFfmpeg(cancellationToken);
        }

        return _ffprobePath;
    }

    /// <summary>Reads path-based video metadata with the existing FFprobe and private-audio adapters.</summary>
    /// <param name="inputPath">The original supported container path, borrowed for synchronous inspection.</param>
    /// <returns>Recognized metadata, or null when FFprobe is unavailable or ordinary probing fails.</returns>
    /// <remarks>PSS audio inspection uses bounded temporary ADS storage. A marked retirement failure propagates
    /// its exact owner for caller-managed cleanup before releasing the original source.</remarks>
    public static SfdProbeResult? Probe(string inputPath)
    {
        return Probe(inputPath, CancellationToken.None);
    }

    /// <summary>Reads path-based container metadata using the caller's existing cancellation lifetime.</summary>
    /// <param name="inputPath">The borrowed original video file retained until probing finishes.</param>
    /// <param name="cancellationToken">Cancels executable lookup, PSS ADS work and the external metadata process.</param>
    /// <returns>Recognized metadata, or null after ordinary failure, initial cancellation or unmarked PSS cancellation.</returns>
    /// <exception cref="OperationCanceledException">Cancellation interrupts executable lookup or another throwing probe path.</exception>
    /// <remarks>PSS inspection closes selected temporary storage before returning. Marked errors, including
    /// cancellation with pending retirement, propagate unchanged with their owner. Callers retain that owner
    /// before releasing their source; this overload never disposes the borrowed original asset.</remarks>
    public static SfdProbeResult? Probe(string inputPath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var ffprobe = FindFfprobe(cancellationToken);
        var isPss = Path.GetExtension(inputPath).Equals(".pss", StringComparison.OrdinalIgnoreCase);
        PssAudioExtractor.PssAudioProbeResult? pssAudio;
        try
        {
            pssAudio = isPss ? PssAudioExtractor.Probe(inputPath, cancellationToken) : null;
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested &&
            !AudioProcessRetirement.HasRetirement(error))
        {
            return null;
        }
        var psmfAudio = FfmpegVideoFormats.IsPsmf(inputPath)
            ? PsmfAudioExtractor.Probe(inputPath, cancellationToken)
            : null;
        if (ffprobe == null)
        {
            return null;
        }

        return RunProbe(ffprobe, ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", inputPath],
            inputPath, pssAudio, psmfAudio, null, cancellationToken: cancellationToken);
    }

    /// <summary>
    ///     In-memory variant of <see cref="Probe(string)" />. Pipes the bytes to
    ///     ffprobe via stdin. PSS audio probe is not run (PSS-in-archive is rare
    ///     and its probe requires path-based parsing).
    /// </summary>
    public static SfdProbeResult? Probe(byte[] data, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var ffprobe = FindFfprobe(cancellationToken);
        if (ffprobe == null)
        {
            return null;
        }

        var psmfAudio = FfmpegVideoFormats.IsPsmf(data)
            ? PsmfAudioExtractor.Probe(data, cancellationToken)
            : null;
        return RunProbe(ffprobe, StdinProbeArguments,
            "<stdin>", null, psmfAudio, data, cancellationToken: cancellationToken);
    }

    /// <summary>Runs the existing metadata probe with literal arguments and the complete-output Shared process owner.</summary>
    /// <param name="ffprobe">The captured executable, including a supported test shim.</param>
    /// <param name="arguments">Exact argument tokens; paths and shell programs are never reparsed or split.</param>
    /// <param name="inputPathLabel">The original path or stdin label retained in parsed metadata.</param>
    /// <param name="pssAudio">Existing independently inspected PSS private-audio metadata.</param>
    /// <param name="psmfAudio">Existing independently inspected PSMF private-audio metadata.</param>
    /// <param name="stdinData">Borrowed original encoded bytes, or null for a file-input probe.</param>
    /// <param name="timeout">Whole-run probe deadline; null retains ten seconds.</param>
    /// <param name="cancellationToken">Original probe cancellation; ordinary canceled probing still returns null.</param>
    /// <returns>Recognized metadata after confirmed process retirement, or null after an ordinary failure.</returns>
    /// <remarks>Complete JSON stdout has Shared's explicit 64 MiB bound; oversized output fails instead of
    /// accepting a diagnostic prefix/suffix. Failed process retirement propagates its marked owner before source release.</remarks>
    internal static SfdProbeResult? RunProbe(
        string ffprobe, IReadOnlyList<string> arguments, string inputPathLabel,
        PssAudioExtractor.PssAudioProbeResult? pssAudio,
        PsmfAudioProbeResult? psmfAudio,
        byte[]? stdinData,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        return RunProbeAsync(ffprobe, arguments, inputPathLabel, pssAudio, psmfAudio,
            stdinData, timeout ?? TimeSpan.FromSeconds(10), cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Delegates concurrent pipes, descendants and retirement to Shared without changing game metadata interpretation.</summary>
    /// <param name="ffprobe">The already selected executable.</param>
    /// <param name="arguments">The exact captured argv tokens.</param>
    /// <param name="inputPathLabel">The original source identity used by the unchanged JSON interpreter.</param>
    /// <param name="pssAudio">Existing private PSS audio facts.</param>
    /// <param name="psmfAudio">Existing private PSMF audio facts.</param>
    /// <param name="stdinData">Borrowed encoded input retained until the Shared producer and process drain.</param>
    /// <param name="timeout">The same deadline covers launch, stdin, both output pipes and process completion.</param>
    /// <param name="cancellationToken">Cancels probing; unmarked cancellation remains an ordinary null result.</param>
    /// <returns>Existing parsed metadata, or null after ordinary process, size, JSON or timeout failure.</returns>
    /// <remarks>Marked cleanup errors remain observable with their exact Shared retirement owner. No output file,
    /// playback codec selection, conversion policy or PSS/PSMF interpretation is changed.</remarks>
    private static async Task<SfdProbeResult?> RunProbeAsync(
        string ffprobe, IReadOnlyList<string> arguments, string inputPathLabel,
        PssAudioExtractor.PssAudioProbeResult? pssAudio,
        PsmfAudioProbeResult? psmfAudio, byte[]? stdinData, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var startInfo = new ProcessStartInfo
            {
                FileName = ffprobe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdinData is not null,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            Func<Stream, CancellationToken, Task>? produceInput = stdinData is null
                ? null : (pipe, token) => WriteProcessInputAsync(pipe, stdinData, token);
            // Input EOF must not shorten the whole-run probe deadline. The internal infinite override
            // uses the longest supported pipe grace; public probes always retain their ten-second deadline.
            var result = await MediaProcessRunner.RunOwnedCaptureAsync(startInfo,
                MediaProcessOptions.MaximumCapturedOutputBytes, produceInput,
                completionGrace: timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMilliseconds(uint.MaxValue - 1d),
                diagnosticName: "Video probe",
                cancellationToken: deadline.Token).ConfigureAwait(false);
            using var output = new BorrowedMemoryReadStream(result.StandardOutput);
            using var reader = new StreamReader(output, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var json = await reader.ReadToEndAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return ParseProbeJson(json, inputPathLabel, pssAudio, stdinData?.LongLength, psmfAudio);
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            return null;
        }
    }

    /// <summary>Supplies borrowed probe or encode bytes while accepting the existing successful early-input-close behavior.</summary>
    /// <param name="pipe">Shared's borrowed binary stdin; Shared closes it after this task drains.</param>
    /// <param name="data">The original caller-owned encoded bytes.</param>
    /// <param name="cancellationToken">Shared's coordinated producer cancellation.</param>
    /// <returns>Completion after writes finish or the child closes its input pipe.</returns>
    /// <remarks>Shared schedules and observes the producer. No application worker, process or pipe owner is added.</remarks>
    private static async Task WriteProcessInputAsync(Stream pipe, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            await pipe.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A successful ffprobe or encoder may finish before consuming the complete archive member.
        }
    }

    /// <summary>Converts a path-based container to staged H.264/AAC MP4 using the existing game-audio adapters.</summary>
    /// <param name="inputPath">The original video file retained until synchronous preparation and encoding finish.</param>
    /// <param name="outputDir">The destination directory for the filename-derived MP4.</param>
    /// <param name="progress">Optional progress observer for the unchanged external encoder timeline.</param>
    /// <param name="previewQuality">Whether to retain the existing lower-latency preview encoding settings.</param>
    /// <param name="cancellationToken">Cancels probing, PSS ADS/WAV preparation and encoder work.</param>
    /// <returns>The published MP4 result or existing ordinary failure/Cancelled diagnostic.</returns>
    /// <remarks>The final destination is replaced only after successful recognizable staged output. A marked
    /// input-retirement failure propagates its exact owner rather than becoming an unowned error result.</remarks>
    public static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        IProgress<double>? progress = null,
        bool previewQuality = false,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4(
            inputPath,
            outputDir,
            FindFfmpeg,
            path => Probe(path, cancellationToken),
            RunFfmpeg,
            progress,
            previewQuality,
            null,
            cancellationToken);
    }

    /// <summary>Runs the same container conversion with the caller's complete-batch output stem.</summary>
    /// <param name="inputPath">The borrowed original video path retained through preparation and encoding.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="outputStem">The preplanned safe filename stem, independent of private staging names.</param>
    /// <param name="progress">Optional observer for unchanged encoder progress.</param>
    /// <param name="previewQuality">The existing preview encoding-quality choice.</param>
    /// <param name="cancellationToken">Cancels metadata, selected PSS audio preparation and encoding.</param>
    /// <returns>The published output or ordinary failure/Cancelled result; invalid stems produce the existing diagnostic.</returns>
    /// <remarks>Marked retirement errors propagate unchanged with their exact prerequisites for source-last cleanup.</remarks>
    internal static SfdConvertResult ConvertToMp4WithStem(
        string inputPath,
        string outputDir,
        string outputStem,
        IProgress<double>? progress = null,
        bool previewQuality = false,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4(
            inputPath,
            outputDir,
            FindFfmpeg,
            path => Probe(path, cancellationToken),
            RunFfmpeg,
            progress,
            previewQuality,
            outputStem,
            cancellationToken);
    }

    /// <summary>Runs the path conversion with existing injectable discovery, metadata and encoder callbacks.</summary>
    /// <param name="inputPath">The original borrowed container path, including prepared archive inputs.</param>
    /// <param name="outputDir">The destination directory, created before the captured metadata callback runs.</param>
    /// <param name="findFfmpeg">The existing executable resolver; it does not transfer executable ownership.</param>
    /// <param name="probe">The existing synchronous metadata callback, invoked before conversion admission.</param>
    /// <param name="runFfmpeg">The existing synchronous encoder callback, responsible for draining its subprocess work.</param>
    /// <param name="progress">Optional encoder-progress observer passed through unchanged.</param>
    /// <param name="previewQuality">The existing encoding-quality policy.</param>
    /// <param name="outputStem">The planned safe stem, or null to use the original filename-derived convention.</param>
    /// <param name="cancellationToken">The original token for PSS packet/count/decode/output work and encoding.</param>
    /// <returns>The recognizable published MP4, or the existing ordinary failure/Cancelled result.</returns>
    /// <exception cref="ArgumentNullException">An executable, metadata or encoder callback is null.</exception>
    /// <remarks>Discovery and metadata callback failures outside the conversion boundary propagate as before.
    /// Requested unmarked PSS preparation cancellation returns Cancelled; marked failures retain their original
    /// exception/token and owner. Generated WAV/OMA and MP4 stages are retained behind an unfinished process;
    /// ordinary outcomes retain the existing cleanup/publication policy. Original source paths remain borrowed.</remarks>
    internal static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        Func<string?> findFfmpeg,
        Func<string, SfdProbeResult?> probe,
        FfmpegRunner runFfmpeg,
        IProgress<double>? progress = null,
        bool previewQuality = false,
        string? outputStem = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(findFfmpeg);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(runFfmpeg);

        if (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }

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
        var outputPath = Path.Combine(outputDir,
            (outputStem ?? FfmpegVideoFormats.GetOutputStem(inputPath)) + ".mp4");
        var stagedOutputPath = CreateStagedOutputPath(outputDir);

        var probeResult = probe(inputPath);
        if (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }

        var totalSeconds = probeResult?.Duration.TotalSeconds ?? 0;
        string? tempAudioPath = null;
        var retainedStages = false;
        SfdConvertResult? result = null;
        Exception? operationFailure = null;

        try
        {
            IReadOnlyList<string> arguments;

            if (Path.GetExtension(inputPath).Equals(".pss", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryBuildPssArguments(inputPath, stagedOutputPath, previewQuality, out arguments,
                        out tempAudioPath,
                        out var tempError, cancellationToken))
                {
                    throw new InvalidOperationException(tempError);
                }
            }
            else if (FfmpegVideoFormats.IsPsmf(inputPath))
            {
                if (!TryBuildPsmfArguments(
                        inputPath,
                        null,
                        stagedOutputPath,
                        previewQuality,
                        out arguments,
                        out tempAudioPath,
                        out var tempError))
                {
                    throw new InvalidOperationException(tempError);
                }
            }
            else
            {
                arguments = BuildPassthroughArguments(inputPath, stagedOutputPath, previewQuality);
            }

            result = runFfmpeg(
                ffmpeg,
                arguments,
                stagedOutputPath,
                totalSeconds,
                progress,
                cancellationToken);
            if (!result.Success)
            {
                return result = new SfdConvertResult { ErrorMessage = result.ErrorMessage };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return result = new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            if (!IsRecognizableMp4(stagedOutputPath))
            {
                return result = new SfdConvertResult { ErrorMessage = InvalidMp4OutputError };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return result = new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            File.Move(stagedOutputPath, outputPath, true);
            return result = new SfdConvertResult { Success = true, OutputPath = outputPath };
        }
        catch (Exception failure) when (AudioProcessRetirement.HasRetirement(failure))
        {
            RetainConversionStages(failure, tempAudioPath, stagedOutputPath);
            retainedStages = true;
            throw;
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested &&
            !AudioProcessRetirement.HasRetirement(error))
        {
            operationFailure = error;
            return result = new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex))
        {
            operationFailure = ex;
            return result = new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            if (!retainedStages)
            {
                RetireConversionStages(tempAudioPath, stagedOutputPath, result, operationFailure);
            }
        }
    }

    /// <summary>
    ///     In-memory variant: pipes SFD bytes to ffmpeg via stdin (<c>-i -</c>).
    ///     Used for archive-sourced videos where no filesystem path exists.
    ///     PSS format is not supported via stdin (it needs a second audio-stream
    ///     temp-file input); callers with a PSS byte blob should fall back to a
    ///     temp file + the path-based overload. PSMF is supported: its private
    ///     ATRAC3+ stream is losslessly staged as OMA beside the piped video.
    /// </summary>
    public static SfdConvertResult ConvertToMp4(
        byte[] data,
        string stem,
        string outputDir,
        IProgress<double>? progress = null,
        bool previewQuality = false,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4(
            data,
            stem,
            outputDir,
            FindFfmpeg,
            bytes => Probe(bytes, cancellationToken),
            RunFfmpeg,
            progress,
            previewQuality,
            cancellationToken);
    }

    /// <summary>Runs the existing byte-input conversion with injectable executable, metadata and encoder adapters.</summary>
    /// <param name="data">Borrowed encoded bytes retained until input delivery and process retirement finish.</param>
    /// <param name="stem">The caller's validated output filename stem.</param>
    /// <param name="outputDir">The captured output directory containing the private MP4 stage.</param>
    /// <param name="findFfmpeg">The original executable resolver.</param>
    /// <param name="probe">The original format metadata interpreter.</param>
    /// <param name="runFfmpeg">The owning encoder adapter using complete literal arguments.</param>
    /// <param name="progress">The unchanged encoder progress observer.</param>
    /// <param name="previewQuality">Selects the existing preview preset.</param>
    /// <param name="cancellationToken">The original preparation, encoding and publication cancellation.</param>
    /// <returns>The original normal result after validation/publication, or ordinary failure diagnostic.</returns>
    /// <remarks>Marked retirement errors propagate unchanged with generated audio/output stages retained behind
    /// the unfinished encoder; callers must retire that owner before their original source lease.</remarks>
    internal static SfdConvertResult ConvertToMp4(
        byte[] data,
        string stem,
        string outputDir,
        Func<string?> findFfmpeg,
        Func<byte[], SfdProbeResult?> probe,
        FfmpegRunner runFfmpeg,
        IProgress<double>? progress = null,
        bool previewQuality = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(findFfmpeg);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(runFfmpeg);

        if (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }

        var ffmpeg = findFfmpeg();
        if (ffmpeg == null)
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
        }

        if (!VideoOutputStemPlanner.IsSafeOutputStem(stem))
        {
            return new SfdConvertResult { ErrorMessage = "Output stem must be a safe file-name stem." };
        }

        Directory.CreateDirectory(outputDir);
        var outputPath = Path.Combine(outputDir, stem + ".mp4");
        var stagedOutputPath = CreateStagedOutputPath(outputDir);

        var probeResult = probe(data);
        if (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }

        var totalSeconds = probeResult?.Duration.TotalSeconds ?? 0;
        string? tempAudioPath = null;
        var retainedStages = false;
        SfdConvertResult? result = null;
        Exception? operationFailure = null;

        try
        {
            IReadOnlyList<string> arguments;
            if (FfmpegVideoFormats.IsPsmf(data))
            {
                if (!TryBuildPsmfArguments(
                        null,
                        data,
                        stagedOutputPath,
                        previewQuality,
                        out arguments,
                        out tempAudioPath,
                        out var tempError))
                {
                    throw new InvalidOperationException(tempError);
                }
            }
            else
            {
                arguments = BuildPassthroughArguments(null, stagedOutputPath, previewQuality);
            }

            result = runFfmpeg(
                ffmpeg,
                arguments,
                stagedOutputPath,
                totalSeconds,
                progress,
                cancellationToken,
                data);
            if (!result.Success)
            {
                return result = new SfdConvertResult { ErrorMessage = result.ErrorMessage };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return result = new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            if (!IsRecognizableMp4(stagedOutputPath))
            {
                return result = new SfdConvertResult { ErrorMessage = InvalidMp4OutputError };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return result = new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            File.Move(stagedOutputPath, outputPath, true);
            return result = new SfdConvertResult { Success = true, OutputPath = outputPath };
        }
        catch (Exception failure) when (AudioProcessRetirement.HasRetirement(failure))
        {
            RetainConversionStages(failure, tempAudioPath, stagedOutputPath);
            retainedStages = true;
            throw;
        }
        catch (Exception ex)
        {
            operationFailure = ex;
            return result = new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            if (!retainedStages)
            {
                RetireConversionStages(tempAudioPath, stagedOutputPath, result, operationFailure);
            }
        }
    }

    /// <summary>Builds literal passthrough tokens, retaining every optional audio stream and the existing encode settings.</summary>
    /// <param name="inputPath">Borrowed path or null for binary stdin; never quoted or split.</param>
    /// <param name="outputPath">The caller-owned private MP4 stage.</param>
    /// <param name="previewQuality">Selects the original fast or ultrafast preset.</param>
    /// <returns>The exact argument sequence for the existing input, mapping and output policy.</returns>
    private static IReadOnlyList<string> BuildPassthroughArguments(string? inputPath, string outputPath, bool previewQuality)
    {
        return ["-y", "-i", inputPath ?? "-", "-map", "0:v:0?", "-map", "0:a?",
            .. VideoEncodeArgs(previewQuality), "-c:a", "aac", "-b:a", "192k", outputPath];
    }

    /// <summary>Prepares an optional independent ATRAC3+ OMA input and preserves the original PSMF video/audio maps.</summary>
    /// <param name="inputPath">The original path, or null when encoded bytes are delivered through stdin.</param>
    /// <param name="inputData">Borrowed encoded bytes when no path is supplied.</param>
    /// <param name="outputPath">The caller-owned private MP4 stage.</param>
    /// <param name="previewQuality">Selects the original H.264 preset.</param>
    /// <param name="arguments">Complete literal encoder tokens on success, otherwise an empty list.</param>
    /// <param name="tempAudioPath">The generated OMA path retained by the caller, or null for absent audio.</param>
    /// <param name="error">The existing extraction diagnostic on failure.</param>
    /// <returns>Whether format inspection and the required independent audio input completed.</returns>
    private static bool TryBuildPsmfArguments(
        string? inputPath,
        byte[]? inputData,
        string outputPath,
        bool previewQuality,
        out IReadOnlyList<string> arguments,
        out string? tempAudioPath,
        out string error)
    {
        var candidateAudioPath = Path.Combine(
            Path.GetTempPath(),
            "NeversoftMultitool",
            "PsmfAudio",
            $"{Guid.NewGuid():N}.oma");
        tempAudioPath = candidateAudioPath;

        var extracted = inputPath != null
            ? PsmfAudioExtractor.TryWriteOma(inputPath, candidateAudioPath, out var audio, out error)
            : PsmfAudioExtractor.TryWriteOma(inputData!, candidateAudioPath, out audio, out error);
        if (!extracted)
        {
            arguments = [];
            return false;
        }

        var inputArgument = inputPath ?? "-";
        if (!audio.HasAudio)
        {
            tempAudioPath = null;
            arguments = ["-y", "-i", inputArgument, "-map", "0:v:0", "-an",
                .. VideoEncodeArgs(previewQuality), outputPath];
            error = "";
            return true;
        }

        // FFmpeg's MPEG-PS demuxer does not expose PSP's private ATRAC stream,
        // but its OMA demuxer and native ATRAC3+ decoder do. -xerror makes a
        // decoder error fail the conversion instead of leaving shortened audio.
        arguments = ["-y", "-xerror", "-i", inputArgument, "-i", candidateAudioPath,
            "-map", "0:v:0", "-map", "1:a:0", .. VideoEncodeArgs(previewQuality),
            "-c:a", "aac", "-b:a", "192k", "-shortest", outputPath];
        error = "";
        return true;
    }

    /// <summary>Prepares the independent ADS WAV input before launching the existing PSS video conversion.</summary>
    /// <param name="inputPath">The original PSS path retained until selected audio extraction finishes.</param>
    /// <param name="outputPath">The unchanged private MP4 destination.</param>
    /// <param name="previewQuality">The existing encoding-quality policy.</param>
    /// <param name="arguments">The existing video/audio input mapping on success, otherwise an empty token list.</param>
    /// <param name="tempAudioPath">The candidate WAV path on success or throw; null after ordinary extraction failure.</param>
    /// <param name="error">The existing ordinary extraction diagnostic on false.</param>
    /// <param name="cancellationToken">The original conversion token forwarded into bounded ADS processing.</param>
    /// <returns>Whether a complete WAV and conversion command were prepared.</returns>
    /// <exception cref="OperationCanceledException">Selected audio preparation observes caller cancellation.</exception>
    /// <remarks>The caller owns independent temporary WAV cleanup. Marked ADS retirement errors propagate their
    /// exact owner and original failure before the caller may release source prerequisites; they are not reduced
    /// to false or a diagnostic string.</remarks>
    private static bool TryBuildPssArguments(
        string inputPath,
        string outputPath,
        bool previewQuality,
        out IReadOnlyList<string> arguments,
        out string? tempAudioPath,
        out string error,
        CancellationToken cancellationToken)
    {
        tempAudioPath = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "PssAudio",
            $"{Guid.NewGuid():N}_{Path.GetFileNameWithoutExtension(inputPath)}.wav");

        if (!PssAudioExtractor.TryWriteWav(inputPath, tempAudioPath, out error, cancellationToken))
        {
            arguments = [];
            tempAudioPath = null;
            return false;
        }

        arguments = ["-y", "-i", inputPath, "-i", tempAudioPath, "-map", "0:v:0", "-map", "1:a:0",
            .. VideoEncodeArgs(previewQuality), "-c:a", "aac", "-b:a", "192k", "-shortest", outputPath];
        error = "";
        return true;
    }

    /// <summary>Returns the existing H.264 options, including faststart and the preview-specific preset.</summary>
    /// <param name="previewQuality">True selects ultrafast; false selects fast.</param>
    /// <returns>Literal encoder argument tokens; no source or output paths are included.</returns>
    private static string[] VideoEncodeArgs(bool previewQuality)
    {
        return ["-c:v", "libx264", "-preset", previewQuality ? "ultrafast" : "fast",
            "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart"];
    }

    /// <summary>Runs the owning asynchronous encode from the existing worker/CLI synchronous boundary.</summary>
    /// <param name="ffmpeg">The selected encoder executable.</param>
    /// <param name="arguments">Complete literal argument tokens.</param>
    /// <param name="outputPath">The private output stage; publication remains with the caller.</param>
    /// <param name="totalSeconds">Known duration or zero for indeterminate progress.</param>
    /// <param name="progress">The original progress observer.</param>
    /// <param name="cancellationToken">The caller's original cancellation.</param>
    /// <param name="stdinData">Borrowed encoded bytes, or null for path input.</param>
    /// <returns>The original conversion result after process and input delivery retire.</returns>
    private static SfdConvertResult RunFfmpeg(
        string ffmpeg,
        IReadOnlyList<string> arguments,
        string outputPath,
        double totalSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        byte[]? stdinData = null)
    {
        return RunFfmpegAsync(ffmpeg, arguments, outputPath, totalSeconds, progress,
            cancellationToken, stdinData).GetAwaiter().GetResult();
    }

    /// <summary>Delegates encoding pipes, live progress and ordered process retirement to Shared.</summary>
    /// <param name="ffmpeg">The already selected encoder or test shim.</param>
    /// <param name="arguments">Exact argument tokens; no shell quoting or reparsing is performed.</param>
    /// <param name="outputPath">The caller-owned output stage, never published or deleted by this method.</param>
    /// <param name="totalSeconds">Duration for the original centisecond timestamp interpretation.</param>
    /// <param name="progress">The original synchronous observer; callback failures abort encoding.</param>
    /// <param name="cancellationToken">Original caller cancellation; ordinary cancellation returns Cancelled.</param>
    /// <param name="stdinData">Borrowed binary input or null for path inputs.</param>
    /// <param name="shutdownTimeout">Completion grace after stderr EOF or parent exit; null selects thirty seconds.</param>
    /// <returns>The existing success, nonzero-exit, cancellation, timeout or ordinary-error result after confirmed retirement.</returns>
    /// <remarks>No whole-run deadline is added. Marked failed process retirement propagates unchanged so callers retain
    /// audio/output/input stages before their source leases. Producer completion alone never starts the completion grace.</remarks>
    internal static async Task<SfdConvertResult> RunFfmpegAsync(
        string ffmpeg, IReadOnlyList<string> arguments, string outputPath, double totalSeconds,
        IProgress<double>? progress, CancellationToken cancellationToken, byte[]? stdinData = null,
        TimeSpan? shutdownTimeout = null)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardInput = stdinData is not null,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            var parser = new SfdConversionProgress(totalSeconds, progress);
            Func<Stream, CancellationToken, Task>? produceInput = stdinData is null
                ? null : (pipe, token) => WriteProcessInputAsync(pipe, stdinData, token);
            var result = await MediaProcessRunner.RunOwnedConversionAsync(startInfo, produceInput,
                parser.ConsumeAsync, parser.CompleteAsync, completionGrace: shutdownTimeout,
                diagnosticName: "ffmpeg", cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0
                ? new SfdConvertResult { Success = true, OutputPath = outputPath }
                : new SfdConvertResult { ErrorMessage = $"ffmpeg exited with code {result.ExitCode}" };
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested &&
            !AudioProcessRetirement.HasRetirement(error))
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (TimeoutException error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg timed out while completing conversion" };
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            return new SfdConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Retains generated audio and MP4 stages behind the failed process before a caller may release its input.</summary>
    /// <param name="failure">The original exception carrying the existing process retirement owner.</param>
    /// <param name="audioPath">The independently generated WAV/OMA input, if one was prepared.</param>
    /// <param name="outputPath">The caller's private MP4 stage, even when only partially written.</param>
    /// <remarks>Only explicitly generated files are adopted; original paths and output directories remain borrowed.</remarks>
    private static void RetainConversionStages(Exception failure, string? audioPath, string outputPath)
    {
        var output = new TransactionalTemporaryFile(outputPath);
        var stages = audioPath is null ? new MediaInputOwner(output)
            : new MediaInputOwner(new TransactionalTemporaryFile(audioPath), output);
        AudioProcessRetirement.RetainPrerequisite(failure, stages);
        failure.Data["SfdConverter.StagedOutputPath"] = outputPath;
        if (audioPath is not null)
        {
            failure.Data["SfdConverter.PreparedAudioPath"] = audioPath;
        }
    }

    /// <summary>Retires generated files after ordinary completion without losing failed cleanup or the conversion result.</summary>
    /// <param name="audioPath">The independently generated WAV/OMA input, if present.</param>
    /// <param name="outputPath">The private MP4 stage, never the published destination.</param>
    /// <param name="result">The final conversion, cancellation or published-success result.</param>
    /// <param name="operationFailure">The original unmarked converter failure, if one was caught.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The context-safe retirement bridge disposes the owner; failure transfers that same owner to the exception for retry.")]
    private static void RetireConversionStages(string? audioPath, string outputPath, SfdConvertResult? result,
        Exception? operationFailure)
    {
        var output = new ConversionOutputStage(outputPath);
        var stages = audioPath is null ? new MediaInputOwner(output)
            : new MediaInputOwner(new TransactionalTemporaryFile(audioPath), output);
        try
        {
            AssetInputRetirement.RetireOwner(stages);
        }
        catch (Exception cleanupFailure)
        {
            var failure = operationFailure ?? cleanupFailure;
            failure.Data[StreamingMediaProcess.RetirementDataKey] = stages;
            if (!ReferenceEquals(failure, cleanupFailure))
            {
                failure.Data["SfdConverter.CleanupFailure"] = cleanupFailure;
            }
            failure.Data["SfdConverter.StagedOutputPath"] = outputPath;
            if (audioPath is not null)
            {
                failure.Data["SfdConverter.PreparedAudioPath"] = audioPath;
            }
            if (result is not null)
            {
                failure.Data[VideoConversionOperation.ConversionResultDataKey] = result;
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Deletes only the generated MP4 stage, preserving the legacy injected-directory cleanup case.</summary>
    /// <remarks>TransactionalTemporaryFile is file-only and treats a directory as absent. The existing MediaInputOwner
    /// serializes attempts and remembers success; this adapter never receives the published output or its parent.</remarks>
    /// <param name="path">The exact private path returned by CreateStagedOutputPath.</param>
    private sealed class ConversionOutputStage(string path) : IAsyncDisposable
    {
        /// <summary>Deletes the exact stage file or directory; failures remain available to the owning retry chain.</summary>
        /// <returns>Completion only after the stage is absent.</returns>
        public ValueTask DisposeAsync()
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
                else
                {
                    File.Delete(path);
                }
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(path) && !File.Exists(path))
            {
                // The exact stage is already absent, including when its parent disappeared.
            }
            return ValueTask.CompletedTask;
        }
    }

    internal static SfdProbeResult? ParseProbeJson(
        string json,
        string inputPath,
        PssAudioExtractor.PssAudioProbeResult? pssAudio,
        long? fileSize = null,
        PsmfAudioProbeResult? psmfAudio = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var duration = TimeSpan.Zero;
            if (root.TryGetProperty("format", out var format) &&
                format.TryGetProperty("duration", out var durationEl) &&
                double.TryParse(durationEl.GetString(), CultureInfo.InvariantCulture, out var secs))
            {
                duration = TimeSpan.FromSeconds(secs);
            }

            var width = 0;
            var height = 0;
            var hasUsableVideo = false;
            double frameRate = 0;
            string? videoCodec = null;
            string? audioCodec = null;
            var audioSampleRate = 0;
            var audioChannels = 0;

            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var codecType = stream.TryGetProperty("codec_type", out var ct) ? ct.GetString() : null;

                    if (codecType == "video")
                    {
                        var streamWidth = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                        var streamHeight = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                        if (streamWidth > 0 && streamHeight > 0)
                        {
                            hasUsableVideo = true;
                            width = streamWidth;
                            height = streamHeight;
                            videoCodec = stream.TryGetProperty("codec_name", out var cn) ? cn.GetString() : null;
                            frameRate = 0;
                            if (stream.TryGetProperty("r_frame_rate", out var fr))
                            {
                                var parts = fr.GetString()?.Split('/');
                                if (parts?.Length == 2 &&
                                    double.TryParse(parts[0], CultureInfo.InvariantCulture, out var num) &&
                                    double.TryParse(parts[1], CultureInfo.InvariantCulture, out var den) &&
                                    den > 0)
                                {
                                    frameRate = num / den;
                                }
                            }
                        }
                    }
                    else if (codecType == "audio")
                    {
                        if (stream.TryGetProperty("codec_name", out var cn))
                        {
                            audioCodec = cn.GetString();
                        }

                        if (stream.TryGetProperty("sample_rate", out var sr) &&
                            int.TryParse(sr.GetString(), CultureInfo.InvariantCulture, out var rate))
                        {
                            audioSampleRate = rate;
                        }

                        if (stream.TryGetProperty("channels", out var ch))
                        {
                            audioChannels = ch.GetInt32();
                        }
                    }
                }
            }

            if (!hasUsableVideo)
            {
                return null;
            }

            if (audioCodec == null && pssAudio != null)
            {
                audioCodec = pssAudio.CodecName;
                audioSampleRate = pssAudio.SampleRate;
                audioChannels = pssAudio.Channels;
            }
            else if (audioCodec == null && psmfAudio?.HasAudio == true)
            {
                audioCodec = "atrac3p";
                audioSampleRate = psmfAudio.SampleRate;
                audioChannels = psmfAudio.Channels;
            }

            return new SfdProbeResult
            {
                Duration = duration,
                Width = width,
                Height = height,
                FrameRate = frameRate,
                VideoCodec = videoCodec,
                AudioCodec = audioCodec,
                AudioSampleRate = audioSampleRate,
                AudioChannels = audioChannels,
                FileSize = fileSize ?? new FileInfo(inputPath).Length
            };
        }
        catch
        {
            return null;
        }
    }

    private static string CreateStagedOutputPath(string outputDirectory)
    {
        return Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.tmp.mp4");
    }

    /// <summary>
    ///     A successful process exit is not sufficient: ffmpeg can leave an
    ///     empty or partial file behind after a broken pipe. Require a complete
    ///     leading ISO-BMFF file-type box before replacing a prior destination.
    /// </summary>
    internal static bool IsRecognizableMp4(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 16)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[16];
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                header.Length,
                FileOptions.SequentialScan);
            stream.ReadExactly(header);

            var boxSize = BinaryPrimitives.ReadUInt32BigEndian(header);
            return header[4] == 'f'
                   && header[5] == 't'
                   && header[6] == 'y'
                   && header[7] == 'p'
                   && boxSize >= 16
                   && boxSize <= info.Length;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            /* best effort */
        }
    }

    private static void TryDeletePath(string path)
    {
        TryDeleteFile(path);
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            /* best effort */
        }
    }

    internal delegate SfdConvertResult FfmpegRunner(
        string ffmpeg,
        IReadOnlyList<string> arguments,
        string outputPath,
        double totalSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        byte[]? stdinData = null);
}
