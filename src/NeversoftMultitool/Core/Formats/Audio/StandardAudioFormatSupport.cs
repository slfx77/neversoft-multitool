using System.Diagnostics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Audio;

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

            using var observed = new WaveSourceReadStream(input);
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

        string? stagedOutputPath = null;
        var stagingDirectory = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Wma");
        var inputPath = Path.Combine(stagingDirectory, $"{Guid.NewGuid():N}.wma");
        try
        {
            var outputPath = PrepareOutputPath(outputStem, outputDirectory);
            stagedOutputPath = CreateStagedOutputPath(outputDirectory);
            Directory.CreateDirectory(stagingDirectory);
            File.WriteAllBytes(inputPath, data);

            if (!transcoder(inputPath, stagedOutputPath, out var error))
            {
                return new AudioConvertResult { ErrorMessage = error };
            }

            if (!File.Exists(stagedOutputPath)
                || ProbeWaveAsync(new FileSystemAssetSource(stagedOutputPath)).GetAwaiter().GetResult() == null)
            {
                return new AudioConvertResult { ErrorMessage = "ffmpeg produced no playable WAV audio" };
            }

            File.Move(stagedOutputPath, outputPath, true);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDelete(inputPath);
            TryDelete(stagedOutputPath);
        }
    }

    private static bool RunFfmpeg(string inputPath, string outputPath, out string error)
    {
        var ffmpeg = SfdConverter.FindFfmpeg();
        if (ffmpeg == null)
        {
            error = "ffmpeg not found on PATH";
            return false;
        }

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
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
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.Start();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try
            {
                process.Kill(true);
            }
            catch
            {
                // The process may have exited between the timeout and Kill.
            }

            error = "ffmpeg timed out while decoding WMA audio";
            return false;
        }

        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode == 0 && File.Exists(outputPath))
        {
            error = "";
            return true;
        }

        error = string.IsNullOrWhiteSpace(stderr)
            ? $"ffmpeg exited with code {process.ExitCode}"
            : stderr.Trim();
        return false;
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
