using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Processes;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     Converts CRI Sofdec (SFD) video files to MP4 using ffmpeg.
///     SFD files are MPEG-PS containers with MPEG-1 video and ADX audio,
///     used in Dreamcast games (Spider-Man DC, THPS2 DC).
/// </summary>
public static partial class SfdConverter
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
                ? null : (pipe, token) => WriteProbeInputAsync(pipe, stdinData, token);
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

    /// <summary>Supplies borrowed probe bytes while accepting the existing successful early-input-close behavior.</summary>
    /// <param name="pipe">Shared's borrowed binary stdin; Shared closes it after this task drains.</param>
    /// <param name="data">The original caller-owned encoded bytes.</param>
    /// <param name="cancellationToken">Shared's coordinated producer cancellation.</param>
    /// <returns>Completion after writes finish or the child closes its input pipe.</returns>
    /// <remarks>Shared schedules and observes the producer. No application worker, process or pipe owner is added.</remarks>
    private static async Task WriteProbeInputAsync(Stream pipe, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            await pipe.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A successful ffprobe may finish before consuming the complete archive member.
        }
    }

    private static Task StartProcessInput(StreamWriter input, byte[] data, CancellationToken cancellationToken)
    {
        // Schedule pipe writes off the caller thread. The caller cancels and observes this
        // task before disposing the process; late pipe faults are observed during cleanup.
        return Task.Run(() => WriteProcessInputAsync(input, data, cancellationToken), cancellationToken);
    }

    private static async Task WriteProcessInputAsync(StreamWriter input, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            await input.BaseStream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await input.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A probe or decoder may close stdin before accepting the whole
            // archive member. Keep draining diagnostics and check its exit code.
        }
        finally
        {
            try
            {
                input.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // The child already exited and closed the pipe; nothing to flush.
            }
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
    /// exception/token and owner. Independent temporary WAV/MP4 outputs follow the existing cleanup/publication
    /// policy and do not own the selected ADS stage retained by such a failure.</remarks>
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

        try
        {
            string arguments;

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

            var result = runFfmpeg(
                ffmpeg,
                arguments,
                stagedOutputPath,
                totalSeconds,
                progress,
                cancellationToken);
            if (!result.Success)
            {
                return new SfdConvertResult { ErrorMessage = result.ErrorMessage };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            if (!IsRecognizableMp4(stagedOutputPath))
            {
                return new SfdConvertResult { ErrorMessage = InvalidMp4OutputError };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            File.Move(stagedOutputPath, outputPath, true);
            return new SfdConvertResult { Success = true, OutputPath = outputPath };
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested &&
            !AudioProcessRetirement.HasRetirement(error))
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex))
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDeleteFile(tempAudioPath);
            TryDeletePath(stagedOutputPath);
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

        try
        {
            string arguments;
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

            var result = runFfmpeg(
                ffmpeg,
                arguments,
                stagedOutputPath,
                totalSeconds,
                progress,
                cancellationToken,
                data);
            if (!result.Success)
            {
                return new SfdConvertResult { ErrorMessage = result.ErrorMessage };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            if (!IsRecognizableMp4(stagedOutputPath))
            {
                return new SfdConvertResult { ErrorMessage = InvalidMp4OutputError };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            File.Move(stagedOutputPath, outputPath, true);
            return new SfdConvertResult { Success = true, OutputPath = outputPath };
        }
        catch (Exception ex)
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDeleteFile(tempAudioPath);
            TryDeletePath(stagedOutputPath);
        }
    }

    private static string BuildPassthroughArguments(string? inputPath, string outputPath, bool previewQuality)
    {
        // Bink can carry multiple language/audio tracks. Keep the same explicit
        // mapping for filesystem and archive/stdin inputs; ffmpeg's automatic
        // selection otherwise silently keeps only one audio stream. Optional
        // maps also preserve support for video-only and audio-only sources.
        // Specialized PSS/PSMF routes retain their separate audio-input maps.
        var inputArgument = inputPath != null ? $"\"{inputPath}\"" : "-";
        return $"-y -i {inputArgument} -map 0:v:0? -map 0:a? {VideoEncodeArgs(previewQuality)} " +
               $"-c:a aac -b:a 192k \"{outputPath}\"";
    }

    private static bool TryBuildPsmfArguments(
        string? inputPath,
        byte[]? inputData,
        string outputPath,
        bool previewQuality,
        out string arguments,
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
            arguments = "";
            return false;
        }

        var inputArgument = inputPath != null ? $"\"{inputPath}\"" : "-";
        if (!audio.HasAudio)
        {
            tempAudioPath = null;
            arguments =
                $"-y -i {inputArgument} -map 0:v:0 -an {VideoEncodeArgs(previewQuality)} " +
                $"\"{outputPath}\"";
            error = "";
            return true;
        }

        // FFmpeg's MPEG-PS demuxer does not expose PSP's private ATRAC stream,
        // but its OMA demuxer and native ATRAC3+ decoder do. -xerror makes a
        // decoder error fail the conversion instead of leaving shortened audio.
        arguments =
            $"-y -xerror -i {inputArgument} -i \"{candidateAudioPath}\" " +
            $"-map 0:v:0 -map 1:a:0 {VideoEncodeArgs(previewQuality)} " +
            $"-c:a aac -b:a 192k -shortest \"{outputPath}\"";
        error = "";
        return true;
    }

    /// <summary>Prepares the independent ADS WAV input before launching the existing PSS video conversion.</summary>
    /// <param name="inputPath">The original PSS path retained until selected audio extraction finishes.</param>
    /// <param name="outputPath">The unchanged private MP4 destination.</param>
    /// <param name="previewQuality">The existing encoding-quality policy.</param>
    /// <param name="arguments">The existing video/audio input mapping on success, otherwise an empty string.</param>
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
        out string arguments,
        out string? tempAudioPath,
        out string error,
        CancellationToken cancellationToken)
    {
        tempAudioPath = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "PssAudio",
            $"{Guid.NewGuid():N}_{Path.GetFileNameWithoutExtension(inputPath)}.wav");

        if (!PssAudioExtractor.TryWriteWav(inputPath, tempAudioPath, out error, cancellationToken))
        {
            arguments = "";
            tempAudioPath = null;
            return false;
        }

        arguments =
            $"-y -i \"{inputPath}\" -i \"{tempAudioPath}\" -map 0:v:0 -map 1:a:0 {VideoEncodeArgs(previewQuality)} -c:a aac -b:a 192k -shortest \"{outputPath}\"";
        error = "";
        return true;
    }

    /// <summary>
    ///     Shared H.264 encode options. faststart moves the moov atom to the
    ///     front (seekable/streamable output, matching the STR/VID paths);
    ///     previews trade compression for startup latency with ultrafast.
    /// </summary>
    private static string VideoEncodeArgs(bool previewQuality)
    {
        var preset = previewQuality ? "ultrafast" : "fast";
        return $"-c:v libx264 -preset {preset} -crf 23 -pix_fmt yuv420p -movflags +faststart";
    }

    private static SfdConvertResult RunFfmpeg(
        string ffmpeg,
        string arguments,
        string outputPath,
        double totalSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        byte[]? stdinData = null)
    {
        return RunFfmpegAsync(ffmpeg, arguments, outputPath, totalSeconds, progress,
            cancellationToken, stdinData).GetAwaiter().GetResult();
    }

    /// <summary>
    ///     Feeds archive bytes and drains progress concurrently with the process
    ///     lifetime. Encoding has no arbitrary whole-movie deadline: cancellation
    ///     is always observed, and the completion grace begins only after stderr
    ///     closes or the process exits. Publication and staged-file deletion stay
    ///     with the caller, never this process runner.
    /// </summary>
    internal static async Task<SfdConvertResult> RunFfmpegAsync(
        string ffmpeg,
        string arguments,
        string outputPath,
        double totalSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        byte[]? stdinData = null,
        TimeSpan? shutdownTimeout = null)
    {
        using var ioCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var process = new Process();
        var started = false;
        Task? pendingIo = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completionGrace = shutdownTimeout ?? TimeSpan.FromSeconds(30);
            if (completionGrace <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(shutdownTimeout));
            }

            process.StartInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardInput = stdinData != null,
                CreateNoWindow = true
            };
            started = process.Start();
            if (!started)
            {
                return new SfdConvertResult { ErrorMessage = "ffmpeg could not be started" };
            }

            var stderr = ReadConversionProgressAsync(
                process.StandardError, totalSeconds, progress, ioCancellation.Token);
            var input = stdinData == null
                ? Task.CompletedTask
                : StartProcessInput(process.StandardInput, stdinData, ioCancellation.Token);
            var exit = process.WaitForExitAsync(ioCancellation.Token);
            pendingIo = Task.WhenAll(stderr, input, exit);

            // Do not block in EndOfStream/ReadLine before checking Cancel. Also
            // observe a progress-reader failure immediately, even if the child
            // remains alive waiting for input or with a blocked diagnostic pipe.
            var completed = await Task.WhenAny(stderr, exit).WaitAsync(cancellationToken).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
            await pendingIo.WaitAsync(completionGrace, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode == 0
                ? new SfdConvertResult { Success = true, OutputPath = outputPath }
                : new SfdConvertResult { ErrorMessage = $"ffmpeg exited with code {process.ExitCode}" };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (TimeoutException)
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg timed out while completing conversion" };
        }
        catch (Exception ex)
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            await ioCancellation.CancelAsync().ConfigureAwait(false);
            if (started)
            {
                try
                {
                    // PATH shims can own a native child. Kill only our process
                    // tree, and never let failed OS cleanup become another hang.
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }

                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
                                               or TimeoutException or NotSupportedException)
                {
                    // The process is already gone or cannot be signalled; the caller reports the real failure.
                }
            }

            if (pendingIo != null)
            {
                try
                {
                    await pendingIo.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // All input/output work remains owned and observed, even
                    // when an OS pipe completes only after Process.Dispose.
                    _ = pendingIo.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
        }
    }

    private static async Task ReadConversionProgressAsync(
        StreamReader stderr, double totalSeconds, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        while (await stderr.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (progress == null || totalSeconds <= 0)
            {
                continue;
            }

            var match = TimePattern().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var currentSeconds =
                double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 +
                double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60 +
                double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) +
                double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) / 100.0;
            progress.Report(Math.Min(currentSeconds / totalSeconds, 1.0));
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

    [GeneratedRegex(@"time=(\d{2}):(\d{2}):(\d{2})\.(\d{2})")]
    private static partial Regex TimePattern();

    internal delegate SfdConvertResult FfmpegRunner(
        string ffmpeg,
        string arguments,
        string outputPath,
        double totalSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        byte[]? stdinData = null);
}
