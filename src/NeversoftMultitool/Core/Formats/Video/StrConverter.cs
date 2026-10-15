using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     Converts PS1 STR (MDEC) video files to MP4.
///     Pipeline: demux → decode frames (MdecDecoder) → pipe raw RGB to ffmpeg stdin.
///     Audio: extract XA sectors → XaDecoder → temp WAV → ffmpeg muxes audio+video.
/// </summary>
public static class StrConverter
{
    private const string ScratchAudioStem = "audio";
    internal const string RetainedOutputPathDataKey = "StrConverter.OutputPath";
    internal const string RetainedScratchDirectoryDataKey = "StrConverter.ScratchDirectory";
    internal const string RetirementDiagnosticDataKey = "StrConverter.RetirementDiagnostic";

    /// <summary>Encodes through one retained input lease, consuming that lease on ordinary completion or transferring it with a marked failure.</summary>
    /// <param name="ffmpeg">The resolved encoder executable.</param><param name="args">Literal encoder arguments.</param>
    /// <param name="reader">The retained source reader.</param><param name="metadata">Counted video geometry and timing.</param>
    /// <param name="outputPath">The directly written destination.</param><param name="progress">Original completed-frame observer.</param>
    /// <param name="inputOwner">Transferred nonfinal reference to generated inputs and the original stream.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param><returns>The legacy conversion result after retirement.</returns>
    internal delegate SfdConvertResult EncoderRunner(string ffmpeg, IReadOnlyList<string> args,
        StrStreamReader reader, StrStreamMetadata metadata, string outputPath, IProgress<double>? progress,
        MediaInputLease? inputOwner, CancellationToken cancellationToken);

    /// <summary>
    ///     Probes an STR file through sector headers without buffering compressed frames.
    /// </summary>
    /// <param name="inputPath">The source file to open for the duration of the probe.</param>
    /// <returns>Metadata, or null when the source cannot be read or has no recognized complete video frames.</returns>
    public static StrProbeResult? Probe(string inputPath)
    {
        try
        {
            using var input = File.OpenRead(inputPath);
            return Probe(input);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Probes a borrowed seekable input without reading complete compressed payloads or disposing the source.</summary>
    /// <param name="input">The readable seekable source, retained by its caller throughout the probe.</param>
    /// <returns>The original probe metadata, or null for unreadable or unsupported input.</returns>
    internal static StrProbeResult? Probe(Stream input)
    {
        try
        {
            var reader = new StrStreamReader(input, posterProfile: false);
            if (!reader.IsStrFile())
            {
                return null;
            }

            var metadata = reader.Scan();
            if (metadata.FrameCount == 0)
            {
                return null;
            }

            return new StrProbeResult
            {
                Width = metadata.Width,
                Height = metadata.Height,
                FrameCount = checked((int)metadata.FrameCount),
                HasAudio = metadata.HasAudio,
                FileSize = input.Length
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Converts an STR file to MP4 using MDEC decoding + ffmpeg encoding.
    /// </summary>
    /// <param name="inputPath">The original STR source.</param><param name="outputDir">Destination directory.</param>
    /// <param name="progress">Receives complete-frame fractions.</param><param name="cancellationToken">Cancels reads and encoding.</param>
    /// <returns>The existing direct-output conversion result after ordinary retirement.</returns>
    /// <remarks>Unfinished retirement propagates its marked original exception so callers can retain the source until explicit retry.</remarks>
    public static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4Core(
            inputPath,
            outputDir,
            () => SfdConverter.FindFfmpeg(cancellationToken),
            File.OpenRead,
            RunFfmpegPipeline,
            progress,
            null,
            cancellationToken);
    }

    /// <summary>Converts with an already planned safe batch output stem.</summary>
    /// <param name="inputPath">The original STR source.</param><param name="outputDir">Destination directory.</param>
    /// <param name="outputStem">Safe selected output stem.</param><param name="progress">Original frame observer.</param>
    /// <param name="cancellationToken">Original source and encoding cancellation.</param>
    /// <returns>The conversion result after all ordinary input retirement.</returns>
    internal static SfdConvertResult ConvertToMp4WithStem(
        string inputPath,
        string outputDir,
        string outputStem,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4Core(inputPath, outputDir, () => SfdConverter.FindFfmpeg(cancellationToken),
            File.OpenRead, RunFfmpegPipeline, progress, outputStem, cancellationToken);
    }

    /// <summary>Retains generated audio and the exact original stream until the encoding owner has drained.</summary>
    /// <param name="inputPath">The source STR file.</param><param name="outputDir">The destination directory.</param>
    /// <param name="findFfmpeg">Resolves the encoder without opening a replacement source.</param>
    /// <param name="openInput">Opens the single owned source stream.</param><param name="runEncoder">Consumes its supplied input lease.</param>
    /// <param name="progress">Original completed-frame observer.</param><param name="outputStem">Optional safe output stem.</param>
    /// <param name="cancellationToken">Cancels source reads and encoding.</param>
    /// <returns>The existing conversion result after ordinary cleanup.</returns>
    /// <remarks>Ordinary failures preserve best-effort deletion. Failed retirement instead propagates the original marked
    /// exception, retaining process, generated files and source in that order for explicit retry; no MP4 staging is added.</remarks>
    internal static SfdConvertResult ConvertToMp4Core(string inputPath, string outputDir,
        Func<string?> findFfmpeg, Func<string, Stream> openInput, EncoderRunner runEncoder,
        IProgress<double>? progress = null, string? outputStem = null, CancellationToken cancellationToken = default)
    {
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
            (outputStem ?? Path.GetFileNameWithoutExtension(inputPath)) + ".mp4");
        var files = new StrConversionFiles(outputPath);
        IAsyncDisposable? ownedInputs = files;
        Exception? operationFailure = null;
        SfdConvertResult? result = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = openInput(inputPath);
            var inputOwner = new MediaInputOwner(files, input);
            ownedInputs = inputOwner;
            var reader = new StrStreamReader(input, posterProfile: false, cancellationToken);
            if (!reader.IsStrFile(cancellationToken))
            {
                return new SfdConvertResult { ErrorMessage = "Not a valid PS1 STR file" };
            }
            var metadata = reader.Scan(cancellationToken);
            if (metadata.FrameCount == 0)
            {
                return new SfdConvertResult { ErrorMessage = "No video frames found in STR file" };
            }

            cancellationToken.ThrowIfCancellationRequested();
            files.ScratchDirectory = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "StrConvert",
                Guid.NewGuid().ToString("N"));
            var tempWavPath = PrepareAudio(reader, files.ScratchDirectory, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var args = BuildFfmpegArgs(metadata.Width, metadata.Height, metadata.FrameRate, tempWavPath, outputPath);
            result = runEncoder(ffmpeg, args, reader, metadata, outputPath, progress,
                inputOwner.AcquireLease(), cancellationToken);
            files.DeleteOutput = !result.Success;
            return result;
        }
        catch (Exception failure)
        {
            operationFailure = failure;
            files.DeleteOutput = true;
            if (AudioProcessRetirement.HasRetirement(failure))
            {
                files.RequireRetirement();
                AudioProcessRetirement.RetainPrerequisite(failure, ownedInputs);
                ownedInputs = null;
                RecordRetainedInputs(failure, files, encoderPending: true);
                throw;
            }
            result = new SfdConvertResult { ErrorMessage = failure.Message };
            return result;
        }
        finally
        {
            if (ownedInputs != null)
            {
                try
                {
                    ownedInputs.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanupFailure)
                {
                    var primary = operationFailure ?? cleanupFailure;
                    primary.Data[StreamingMediaProcess.RetirementDataKey] = ownedInputs;
                    if (!ReferenceEquals(primary, cleanupFailure))
                    {
                        primary.Data["StrConverter.CleanupFailure"] = cleanupFailure;
                    }
                    if (result != null)
                    {
                        primary.Data[VideoConversionOperation.ConversionResultDataKey] = result;
                    }
                    RecordRetainedInputs(primary, files, encoderPending: false);
                    ExceptionDispatchInfo.Capture(primary).Throw();
                }
            }
        }
    }

    /// <summary>Attaches retained paths and the former cleanup diagnostic without replacing the original error or token.</summary>
    /// <param name="failure">The original exception carrying an ordered retirement owner.</param>
    /// <param name="files">The exact generated paths still associated with the conversion.</param>
    /// <param name="encoderPending">Whether an encoder owner, rather than only input cleanup, remains unretired.</param>
    private static void RecordRetainedInputs(Exception failure, StrConversionFiles files, bool encoderPending)
    {
        failure.Data[RetainedOutputPathDataKey] = files.OutputPath;
        if (files.ScratchDirectory != null)
        {
            failure.Data[RetainedScratchDirectoryDataKey] = files.ScratchDirectory;
        }
        var diagnostic = encoderPending
            ? "Encoder cleanup could not confirm exit" : "Conversion input cleanup did not complete";
        failure.Data[RetirementDiagnosticDataKey] = $"{failure.Message}. {diagnostic}; " +
            $"retained output '{files.OutputPath}' and scratch directory '{files.ScratchDirectory}'.";
    }

    /// <summary>Preserves byte-input callers while sharing the original channel and scratch-file policy.</summary>
    /// <param name="data">The borrowed STR or normalized XA bytes.</param>
    /// <param name="inputPath">The original source name, intentionally excluded from scratch path construction.</param>
    /// <param name="scratchDirectory">The exclusively owned conversion scratch directory.</param>
    /// <returns>The first decoded channel's WAV, or null when audio is absent or cannot be decoded.</returns>
    internal static string? PrepareAudio(byte[] data, string inputPath, string scratchDirectory)
    {
        _ = inputPath;
        using var input = new MemoryStream(data, writable: false);
        var reader = new StrStreamReader(input, posterProfile: false);
        return PrepareAudio(reader, scratchDirectory, CancellationToken.None);
    }

    /// <summary>Extracts XA audio from the retained source while preserving channel selection and owned scratch names.</summary>
    /// <param name="reader">The reader borrowing the conversion input.</param>
    /// <param name="scratchDirectory">The exclusively owned conversion scratch directory.</param>
    /// <param name="cancellationToken">Cancels source scans, sector decoding and output writes between bounded blocks.</param>
    /// <returns>The first decoded channel's WAV, or null when audio is absent or cannot be decoded.</returns>
    /// <remarks>Both sectored XA and the legacy malformed-subheader raw fallback use bounded buffers.</remarks>
    internal static string? PrepareAudio(StrStreamReader reader, string scratchDirectory, CancellationToken cancellationToken)
    {
        var channels = new Dictionary<int, (long Sectors, byte Coding)>();
        var validSubheaders = true;
        reader.VisitAudioSectors(headerMemory =>
        {
            var header = headerMemory.Span;
            validSubheaders &= header[..4].SequenceEqual(header.Slice(4, 4));
            var channel = header[1];
            if (channels.TryGetValue(channel, out var info))
            {
                channels[channel] = (info.Sectors + 1, info.Coding);
            }
            else
            {
                channels.Add(channel, (1, header[3]));
            }
        }, headersOnly: true, cancellationToken: cancellationToken);

        if (channels.Count == 0)
        {
            return null;
        }

        Directory.CreateDirectory(scratchDirectory);
        // Never derive a path inside owned scratch from an input leaf: names
        // such as "...str" reduce to ".." and would escape the GUID directory.
        if (!validSubheaders)
        {
            // Preserve the existing malformed/raw fallback and its scratch side effects. It never supplies muxed audio.
            StrRawAudioFallback.Prepare(reader, channels.Values.Sum(info => info.Sectors),
                Path.Combine(scratchDirectory, ScratchAudioStem + ".wav"), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        var multipleChannels = channels.Count > 1;
        string? firstWav = null;
        foreach (var channel in channels.Keys.Order())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = channels[channel];
            var path = multipleChannels
                ? Path.Combine(scratchDirectory, ScratchAudioStem, $"ch{channel:D2}.wav")
                : Path.Combine(scratchDirectory, ScratchAudioStem + ".wav");
            if (!WriteXaChannel(reader, channel, info.Coding, info.Sectors, path, cancellationToken))
            {
                return null;
            }

            firstWav ??= path;
        }

        return firstWav;
    }

    /// <summary>Writes one XA channel with sector-sized sample storage and the original continuous ADPCM history.</summary>
    /// <param name="reader">The borrowed input reader, which filters original normalized sectors.</param>
    /// <param name="channel">The exact XA channel byte.</param><param name="coding">The first sector's unchanged coding byte.</param>
    /// <param name="sectorCount">The validated number of matching sectors used for the PCM header.</param>
    /// <param name="path">The same caller-owned scratch WAV path as the byte decoder produces.</param>
    /// <param name="cancellationToken">Cancels source reads and bounded decoding/output work.</param>
    /// <returns>False for decoder or output failures, preserving the existing video-only fallback.</returns>
    /// <remarks>Source read failures and cancellation propagate; partial scratch output remains owned by the caller.</remarks>
    private static bool WriteXaChannel(StrStreamReader reader, int channel, byte coding, long sectorCount,
        string path, CancellationToken cancellationToken)
    {
        var stereo = (coding & 0x01) != 0;
        var channelCount = stereo ? 2 : 1;
        var sampleRate = (coding & 0x04) != 0 ? 18900 : 37800;
        var history = new double[channelCount, 2];
        var samples = new List<short>(XaDecoder.SamplesPerSector);
        var pcm = new byte[XaDecoder.SamplesPerSector * sizeof(short)];
        Exception? sourceFailure = null;
        Exception? outputFailure = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = File.Create(path);
            WavWriter.WritePcm16Header(output, sampleRate, channelCount,
                checked(sectorCount * XaDecoder.SamplesPerSector / channelCount));
            try
            {
                reader.VisitAudioSectors(sector =>
                {
                    try
                    {
                        samples.Clear();
                        XaDecoder.DecodeSector(sector.Span, history, stereo, samples, cancellationToken);
                        for (var index = 0; index < samples.Count; index++)
                        {
                            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * sizeof(short)), samples[index]);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(pcm.AsSpan(0, samples.Count * sizeof(short)));
                    }
                    catch (Exception failure)
                    {
                        outputFailure = failure;
                        throw;
                    }
                }, channelFilter: channel, cancellationToken: cancellationToken);
            }
            catch (Exception failure) when (!ReferenceEquals(failure, outputFailure))
            {
                sourceFailure = failure;
                throw;
            }

            return true;
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested &&
                                        !ReferenceEquals(failure, sourceFailure))
        {
            return false;
        }
    }

    /// <summary>Builds the unchanged STR encoding options as literal argument tokens.</summary>
    /// <param name="width">Original frame width.</param><param name="height">Original frame height.</param>
    /// <param name="frameRate">Source rate rounded to the existing invariant two decimals.</param>
    /// <param name="audioPath">Prepared first-channel WAV, or null for video-only encoding.</param>
    /// <param name="outputPath">The direct MP4 destination.</param><returns>Arguments requiring no shell parsing.</returns>
    private static IReadOnlyList<string> BuildFfmpegArgs(int width, int height, double frameRate,
        string? audioPath, string outputPath)
    {
        var formattedFrameRate = frameRate.ToString("F2", CultureInfo.InvariantCulture);
        if (audioPath != null)
        {
            return ["-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{width}x{height}",
                "-r", formattedFrameRate, "-i", "pipe:0", "-i", audioPath, "-c:v", "libx264", "-preset", "fast",
                "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-c:a", "aac", "-b:a", "128k",
                "-shortest", outputPath];
        }
        return ["-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{width}x{height}",
            "-r", formattedFrameRate, "-i", "pipe:0", "-c:v", "libx264", "-preset", "fast", "-crf", "23",
            "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-an", outputPath];
    }

    /// <summary>Preserves the existing synchronous conversion boundary while Shared owns the encoder lifecycle.</summary>
    /// <param name="ffmpeg">The encoder executable.</param><param name="args">Literal encoding arguments.</param>
    /// <param name="reader">The retained source reader.</param><param name="metadata">Frame geometry and count.</param>
    /// <param name="outputPath">Direct destination.</param><param name="progress">Original frame progress observer.</param>
    /// <param name="inputOwner">Transferred nonfinal source reference.</param><param name="cancellationToken">Original cancellation.</param>
    /// <returns>The legacy result after process retirement.</returns>
    private static SfdConvertResult RunFfmpegPipeline(string ffmpeg, IReadOnlyList<string> args,
        StrStreamReader reader, StrStreamMetadata metadata, string outputPath, IProgress<double>? progress,
        MediaInputLease? inputOwner, CancellationToken cancellationToken)
    {
        return RunFfmpegPipelineAsync(ffmpeg, args, reader, metadata, outputPath, progress, inputOwner,
            cancellationToken: cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Pipes unchanged decoded frames through Shared's after-input completion and ordered retirement profile.</summary>
    /// <param name="ffmpeg">Resolved encoder or process-test shim.</param><param name="args">Literal arguments.</param>
    /// <param name="reader">Borrowed reader, retained by inputOwner throughout producer retirement.</param>
    /// <param name="metadata">Counted source frames and geometry.</param><param name="outputPath">Direct destination.</param>
    /// <param name="progress">Original synchronous completed-frame observer.</param>
    /// <param name="inputOwner">Transferred input reference, retired even when launch validation fails.</param>
    /// <param name="completionGrace">Grace after frame delivery/stdin closure or parent exit; null selects the original sixty seconds.</param>
    /// <param name="cancellationToken">Original caller cancellation.</param>
    /// <returns>The original result after confirmed retirement, including nonzero and broken-pipe policy.</returns>
    /// <remarks>No whole-run deadline is added. Stderr retention is bounded by Shared's diagnostic budget;
    /// ordinary CR/LF/CRLF, final and whitespace-only line interpretation is preserved within that budget.</remarks>
    internal static async Task<SfdConvertResult> RunFfmpegPipelineAsync(string ffmpeg, IReadOnlyList<string> args,
        StrStreamReader reader, StrStreamMetadata metadata, string outputPath, IProgress<double>? progress = null,
        MediaInputLease? inputOwner = null, TimeSpan? completionGrace = null, CancellationToken cancellationToken = default)
    {
        Exception? operationFailure = null;
        MediaProcessResult? result = null;
        var blackFrames = 0;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in args)
            {
                startInfo.ArgumentList.Add(argument);
            }
            result = await MediaProcessRunner.RunOwnedConversionAfterInputAsync(startInfo,
                (pipe, token) => Task.Run(() =>
                {
                    PipeFrames(pipe, reader, metadata, progress, token, out var cancelled, out blackFrames);
                    if (cancelled)
                    {
                        token.ThrowIfCancellationRequested();
                    }
                }, CancellationToken.None), inputOwner: inputOwner,
                completionGrace: completionGrace ?? TimeSpan.FromSeconds(60), diagnosticName: "STR ffmpeg",
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            operationFailure = failure;
        }

        // Validation and pre-cancellation can fail before Shared accepts the lease. A completed nonfinal
        // lease is idempotent; a marked pending owner is the only authority allowed to retry its own lease.
        if (inputOwner != null && (operationFailure == null || !AudioProcessRetirement.HasRetirement(operationFailure)))
        {
            try
            {
                await inputOwner.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                var primary = operationFailure ?? cleanupFailure;
                primary.Data[StreamingMediaProcess.RetirementDataKey] = inputOwner;
                if (!ReferenceEquals(primary, cleanupFailure))
                {
                    primary.Data["StrConverter.CleanupFailure"] = cleanupFailure;
                }
                operationFailure = primary;
            }
        }
        if (operationFailure != null)
        {
            if (AudioProcessRetirement.HasRetirement(operationFailure))
            {
                ExceptionDispatchInfo.Capture(operationFailure).Throw();
            }
            if (operationFailure is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            }
            return new SfdConvertResult
            {
                ErrorMessage = operationFailure is TimeoutException
                    ? "ffmpeg timed out while completing conversion" : operationFailure.Message
            };
        }
        var completed = result!;
        if (completed.ExitCode != 0)
        {
            return new SfdConvertResult
            {
                ErrorMessage = GetLastDiagnosticLine(completed.StandardError) ?? $"ffmpeg exited with code {completed.ExitCode}"
            };
        }
        return new SfdConvertResult
        {
            Success = true, OutputPath = outputPath, BlackFramesSubstituted = blackFrames
        };
    }

    /// <summary>Reads the final original ReadLine record without unbounded diagnostic line storage.</summary>
    /// <param name="diagnostics">Shared's bounded decoded diagnostic capture.</param>
    /// <returns>The trimmed last retained record, including empty whitespace records, or null for no legacy record.</returns>
    private static string? GetLastDiagnosticLine(string diagnostics)
    {
        var lastStart = 0;
        var lastLength = -1;
        var start = 0;
        var retainsEmptyRecords = Environment.NewLine.Contains('\r');
        var index = 0;
        while (index < diagnostics.Length)
        {
            if (diagnostics[index] is not ('\r' or '\n'))
            {
                index++;
                continue;
            }
            var length = index - start;
            if (length > 0 || retainsEmptyRecords)
            {
                lastStart = start;
                lastLength = length;
            }
            if (diagnostics[index] == '\r' && index + 1 < diagnostics.Length && diagnostics[index + 1] == '\n')
            {
                index++;
            }
            index++;
            start = index;
        }
        if (start < diagnostics.Length)
        {
            lastStart = start;
            lastLength = diagnostics.Length - start;
        }
        return lastLength < 0 ? null : diagnostics.AsSpan(lastStart, lastLength).Trim().ToString();
    }

    /// <summary>
    ///     Writes each decoded frame to ffmpeg. A frame that fails to decode is
    ///     written as black rather than aborting the conversion, and
    ///     <paramref name="blackFrames" /> reports how many, because the
    ///     substitution is otherwise silent — a stream that fails on every frame
    ///     yields a wholly black video and a successful result.
    /// </summary>
    /// <param name="stdin">The borrowed synchronous encoder pipe; its writes provide backpressure.</param>
    /// <param name="reader">The borrowed source reader, with only its current compressed frame materialized.</param>
    /// <param name="metadata">The frame count and original first-frame dimensions.</param>
    /// <param name="progress">Receives the fraction written after every complete frame.</param>
    /// <param name="cancellationToken">Cancels frame reads or stops between pipe writes.</param>
    /// <param name="cancelled">Whether the source read or next frame was canceled by the supplied token.</param>
    /// <param name="blackFrames">The number of failed decodes replaced with black pixels.</param>
    /// <exception cref="EndOfStreamException">The retained source ends before its counted frames are read.</exception>
    internal static void PipeFrames(Stream stdin, StrStreamReader reader, StrStreamMetadata metadata,
        IProgress<double>? progress,
        CancellationToken cancellationToken, out bool cancelled, out int blackFrames)
    {
        cancelled = false;
        blackFrames = 0;
        var width = metadata.Width;
        var height = metadata.Height;
        var frameCount = checked((int)metadata.FrameCount);
        for (var i = 0; i < frameCount; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                return;
            }

            StrDemuxer.StrFrame frame;
            try
            {
                frame = reader.ReadNextFrame(cancellationToken)
                    ?? throw new EndOfStreamException("STR input ended before all counted frames were read.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                return;
            }

            try
            {
                var rgb = MdecDecoder.DecodeFrame(frame.Data, width, height, cancellationToken: CancellationToken.None);
                stdin.Write(rgb, 0, rgb.Length);
            }
            catch (IOException)
            {
                return; // ffmpeg died — pipe broken
            }
            catch
            {
                // Decode error — write black frame
                blackFrames++;
                try
                {
                    stdin.Write(new byte[width * height * 3]);
                }
                catch (IOException)
                {
                    return;
                }
            }

            progress?.Report((double)(i + 1) / frameCount);
        }
    }

    /// <summary>Preserves ordinary best-effort deletion of a directly written failed conversion.</summary>
    /// <param name="path">The owned failed output, or null when no output was prepared.</param>
    internal static void TryDeleteFile(string? path)
    {
        if (path == null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            /* best effort */
        }
    }

    /// <summary>Preserves ordinary best-effort cleanup of exclusively generated audio scratch.</summary>
    /// <param name="path">The owned scratch directory, or null when no scratch was prepared.</param>
    internal static void TryDeleteDirectory(string? path)
    {
        if (path == null)
        {
            return;
        }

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
}
