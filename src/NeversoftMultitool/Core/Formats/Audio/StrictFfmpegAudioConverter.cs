using System.Diagnostics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Video;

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
