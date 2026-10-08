using System.Diagnostics;
using System.Globalization;
using System.Text;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

public static class Vid1VideoConverter
{
    private const string MissingMp4Error =
        "VID1 native decode completed successfully but did not produce a non-empty regular MP4 file.";

    public static Vid1VideoProbeResult? Probe(string inputPath)
    {
        return TryProbe(inputPath, out var probe, out _)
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
            SfdConverter.FindFfmpeg,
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
            SfdConverter.FindFfmpeg,
            RunNativeDecodePipeline,
            progress,
            outputStem,
            cancellationToken);
    }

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

        if (!TryProbe(inputPath, out _, out var error))
        {
            return new SfdConvertResult { ErrorMessage = error };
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
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var outputPath = Path.Combine(outputDir, (outputStem ?? stem) + ".mp4");
        var stagedOutputPath = Path.Combine(outputDir, $".{Guid.NewGuid():N}.tmp.mp4");
        var tempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Vid1Video", Guid.NewGuid().ToString("N"));
        var tempVideoPath = Path.Combine(tempDir, stem + ".m4v");
        var tempAudioDir = Path.Combine(tempDir, "audio");

        try
        {
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(tempAudioDir);
            progress?.Report(0.05);

            if (!Vid1VideoFile.TryParse(inputPath, out var file, out error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            // Converts every dubbed-language audio track; each becomes its own
            // selectable audio stream in the muxed MP4.
            var audioResult = Vid1AudioExtractor.ConvertToWav(inputPath, tempAudioDir,
                trackIndex: null, cancellationToken: cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }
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

            if (!runNativeDecodePipeline(ffmpeg, file!, audioPaths, stagedOutputPath,
                    progress, cancellationToken, out error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }

            if (!IsNonEmptyRegularFile(stagedOutputPath))
            {
                return new SfdConvertResult { ErrorMessage = MissingMp4Error };
            }

            progress?.Report(1.0);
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
            TryDeleteStagedOutput(stagedOutputPath);
            TryDeleteFile(tempVideoPath);
            TryDeleteDirectory(tempAudioDir);
            TryDeleteDirectory(tempDir);
        }
    }

    public static SfdConvertResult DecodeFrames(
        string inputPath,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryProbe(inputPath, out _, out var error))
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

    internal static SfdConvertResult DecodeNativeFrames(
        string inputPath,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryProbe(inputPath, out _, out var error))
        {
            return new SfdConvertResult { ErrorMessage = error };
        }

        var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
        if (ffmpeg == null)
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
        }

        Directory.CreateDirectory(outputDir);

        try
        {
            if (!Vid1VideoFile.TryParse(inputPath, out var file, out error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            var framePattern = Path.Combine(outputDir, $"{Path.GetFileNameWithoutExtension(inputPath)}_%04d.png");
            if (!RunNativeFrameExport(ffmpeg, file!, framePattern, cancellationToken, out error))
            {
                return new SfdConvertResult { ErrorMessage = error };
            }

            return new SfdConvertResult { Success = true, OutputPath = outputDir };
        }
        catch (Exception ex)
        {
            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
    }

    internal static bool TryProbe(string inputPath, out Vid1VideoProbeResult? probe, out string error)
    {
        probe = null;
        if (!Vid1VideoFile.TryParse(inputPath, out var file, out error))
        {
            return false;
        }

        var audioProbe = Vid1AudioExtractor.Probe(inputPath);
        var fileInfo = new FileInfo(inputPath);
        probe = new Vid1VideoProbeResult
        {
            Duration = file!.Duration,
            Width = file.Width,
            Height = file.Height,
            FrameCount = file.FrameCount,
            FrameRate = file.FrameRate,
            Variant = file.Variant,
            FileSize = fileInfo.Length,
            HasAudio = audioProbe != null,
            AudioSampleRate = audioProbe?.SampleRate ?? 0,
            AudioChannels = audioProbe?.Channels ?? 0
        };
        error = "";
        return true;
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

    private static bool RunNativeDecodePipeline(
        string ffmpegPath,
        Vid1VideoFile file,
        List<string> audioPaths,
        string outputPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        out string error)
    {
        error = "";

        var videoInput = $"-y -f rawvideo -pix_fmt rgb24 -s {file.Width}x{file.Height} " +
                         $"-r {file.FrameRate.ToString("F2", CultureInfo.InvariantCulture)} -i pipe:0";

        string args;
        if (audioPaths.Count > 0)
        {
            // Each dubbed-language track becomes its own selectable audio stream
            // (input 0 is the raw video pipe, audio tracks follow as inputs 1..N).
            var audioInputs = string.Join(' ', audioPaths.Select(static path => $"-i \"{path}\""));
            var videoMap = "-map 0:v:0";
            var audioMaps = string.Join(' ', Enumerable.Range(1, audioPaths.Count).Select(static i => $"-map {i}:a:0"));
            var audioTitles = string.Join(' ', Enumerable.Range(0, audioPaths.Count)
                .Select(static i => $"-metadata:s:a:{i} title=\"Track {i + 1}\""));

            args = $"{videoInput} {audioInputs} {videoMap} {audioMaps} " +
                   $"-c:v libx264 -preset fast -crf 23 -pix_fmt yuv420p -movflags +faststart " +
                   $"-c:a aac -b:a 192k {audioTitles} -shortest \"{outputPath}\"";
        }
        else
        {
            args =
                $"{videoInput} -c:v libx264 -preset fast -crf 23 -pix_fmt yuv420p -movflags +faststart -an \"{outputPath}\"";
        }

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var stderrBuf = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                stderrBuf.AppendLine(e.Data);
            }
        };

        using var killOnCancel = cancellationToken.Register(static state =>
        {
            try
            {
                if (state is Process child)
                {
                    child.Kill();
                }
            }
            catch
            {
                /* already dead */
            }
        }, process);

        process.Start();
        process.BeginErrorReadLine();

        var provider = new Vid1PresentationFrameProvider(file);
        var rgbBuffer = new byte[file.Width * file.Height * 3];
        var frameLimit = GetDebugFrameLimit(file.Frames.Count);
        var totalFrames = frameLimit;
        var decodeProgressBase = 0.10;
        var decodeProgressSpan = 0.85;

        try
        {
            using var stdin = process.StandardInput.BaseStream;
            for (var i = 0; i < frameLimit; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        /* already dead */
                    }

                    TryDeleteFile(outputPath);
                    error = "Cancelled";
                    return false;
                }

                if (!provider.TryDecodeNextFrame(rgbBuffer, out _))
                {
                    break;
                }

                try
                {
                    stdin.Write(rgbBuffer, 0, rgbBuffer.Length);
                }
                catch (IOException)
                {
                    // ffmpeg exited early — stop piping.
                    break;
                }

                if (totalFrames > 0)
                {
                    progress?.Report(decodeProgressBase + decodeProgressSpan * (i + 1) / totalFrames);
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                process.Kill();
            }
            catch
            {
                /* already dead */
            }

            TryDeleteFile(outputPath);
            error = $"native decode failed: {ex.Message}";
            return false;
        }

        if (!process.WaitForExit(60_000))
        {
            try
            {
                process.Kill();
            }
            catch
            {
                /* already dead */
            }

            TryDeleteFile(outputPath);
            error = "ffmpeg timed out";
            return false;
        }

        if (process.ExitCode != 0)
        {
            TryDeleteFile(outputPath);
            var tail = stderrBuf.ToString();
            error = string.IsNullOrWhiteSpace(tail)
                ? $"ffmpeg exited with code {process.ExitCode}"
                : $"ffmpeg exited with code {process.ExitCode}: {tail.Trim()}";
            return false;
        }

        return true;
    }

    private static bool RunNativeFrameExport(
        string ffmpegPath,
        Vid1VideoFile file,
        string framePattern,
        CancellationToken cancellationToken,
        out string error)
    {
        error = "";

        // -fps_mode passthrough keeps the piped frames one-for-one; see the note in
        // the decoded-frame export above for why -vsync 0 cannot be used.
        var args = $"-y -f rawvideo -pix_fmt rgb24 -s {file.Width}x{file.Height} " +
                   $"-r {file.FrameRate.ToString("F2", CultureInfo.InvariantCulture)} -i pipe:0 " +
                   $"-fps_mode passthrough \"{framePattern}\"";

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var stderrBuf = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                stderrBuf.AppendLine(e.Data);
            }
        };

        using var killOnCancel = cancellationToken.Register(static state =>
        {
            try
            {
                if (state is Process child)
                {
                    child.Kill();
                }
            }
            catch
            {
                /* already dead */
            }
        }, process);

        process.Start();
        process.BeginErrorReadLine();

        var provider = new Vid1PresentationFrameProvider(file);
        var rgbBuffer = new byte[file.Width * file.Height * 3];
        var frameLimit = GetDebugFrameLimit(file.Frames.Count);

        try
        {
            using var stdin = process.StandardInput.BaseStream;
            for (var i = 0; i < frameLimit; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        /* already dead */
                    }

                    error = "Cancelled";
                    return false;
                }

                if (!provider.TryDecodeNextFrame(rgbBuffer, out _))
                {
                    break;
                }

                stdin.Write(rgbBuffer, 0, rgbBuffer.Length);
            }
        }
        catch (Exception ex)
        {
            try
            {
                process.Kill();
            }
            catch
            {
                /* already dead */
            }

            error = $"native frame export failed: {ex.Message}";
            return false;
        }

        if (!process.WaitForExit(120_000))
        {
            try
            {
                process.Kill();
            }
            catch
            {
                /* already dead */
            }

            error = "ffmpeg timed out";
            return false;
        }

        if (process.ExitCode == 0)
        {
            return true;
        }

        var tail = stderrBuf.ToString();
        error = string.IsNullOrWhiteSpace(tail)
            ? $"ffmpeg exited with code {process.ExitCode}"
            : $"ffmpeg exited with code {process.ExitCode}: {tail.Trim()}";
        return false;
    }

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

    internal delegate bool NativeDecodePipelineRunner(
        string ffmpegPath,
        Vid1VideoFile file,
        List<string> audioPaths,
        string outputPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        out string error);
}
