using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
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
    public static SfdConvertResult ConvertToMp4(
        string inputPath,
        string outputDir,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvertToMp4Core(
            inputPath,
            outputDir,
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
        return ConvertToMp4Core(inputPath, outputDir, progress, outputStem, cancellationToken);
    }

    /// <summary>Retains one input stream and converts successive frames without buffering the complete video.</summary>
    /// <param name="inputPath">The source STR file.</param>
    /// <param name="outputDir">The destination directory.</param>
    /// <param name="progress">Receives the completed-frame fraction after each pipe write.</param>
    /// <param name="outputStem">An optional validated destination stem.</param>
    /// <param name="cancellationToken">Cancels source reads and encoding.</param>
    /// <returns>The existing success, substitution count, or conversion failure result.</returns>
    private static SfdConvertResult ConvertToMp4Core(
        string inputPath,
        string outputDir,
        IProgress<double>? progress,
        string? outputStem,
        CancellationToken cancellationToken)
    {
        var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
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

        string? tempAudioDirectory = null;
        var encoderRetired = true;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var input = File.OpenRead(inputPath);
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

            // Prepare audio track if present
            tempAudioDirectory = Path.Combine(
                Path.GetTempPath(),
                "NeversoftMultitool",
                "StrConvert",
                Guid.NewGuid().ToString("N"));
            var tempWavPath = PrepareAudio(reader, tempAudioDirectory, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // Build ffmpeg args and run
            var ffmpegArgs = BuildFfmpegArgs(metadata.Width, metadata.Height, metadata.FrameRate, tempWavPath, outputPath);
            var result = RunFfmpegPipeline(ffmpeg, ffmpegArgs, reader, metadata,
                outputPath, progress, cancellationToken, out encoderRetired);
            if (!encoderRetired)
            {
                return new SfdConvertResult
                {
                    ErrorMessage = $"{result.ErrorMessage ?? "ffmpeg did not retire"}. " +
                        $"Encoder cleanup could not confirm exit; retained output '{outputPath}' and scratch directory '{tempAudioDirectory}'."
                };
            }

            if (!result.Success)
            {
                TryDeleteFile(outputPath);
            }

            return result;
        }
        catch (Exception ex)
        {
            if (encoderRetired)
            {
                TryDeleteFile(outputPath);
            }

            return new SfdConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            if (encoderRetired)
            {
                TryDeleteDirectory(tempAudioDirectory);
            }
        }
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

    private static string BuildFfmpegArgs(int width, int height, double frameRate, string? audioPath, string outputPath)
    {
        var formattedFrameRate = frameRate.ToString("F2", CultureInfo.InvariantCulture);
        var videoInput = $"-y -f rawvideo -pix_fmt rgb24 -s {width}x{height} -r {formattedFrameRate} -i pipe:0";

        return audioPath != null
            ? $"{videoInput} -i \"{audioPath}\" -c:v libx264 -preset fast -crf 23 -pix_fmt yuv420p -movflags +faststart " +
              $"-c:a aac -b:a 128k -shortest \"{outputPath}\""
            : $"{videoInput} -c:v libx264 -preset fast -crf 23 -pix_fmt yuv420p -movflags +faststart -an \"{outputPath}\"";
    }

    /// <summary>Pipes frames to one encoder process while retaining the borrowed reader until encoding finishes.</summary>
    /// <param name="ffmpeg">The resolved encoder executable.</param><param name="args">The preserved encoding options.</param>
    /// <param name="reader">The retained input reader, positioned before its first frame.</param>
    /// <param name="metadata">Count and first-frame geometry used by the encoder.</param>
    /// <param name="outputPath">The destination removed on cancellation or conversion failure.</param>
    /// <param name="progress">Receives completed-frame progress.</param><param name="cancellationToken">Cancels reads and the child process.</param>
    /// <param name="encoderRetired">Whether the encoder exited and scratch/output cleanup can safely proceed.</param>
    /// <returns>The existing encoding result and malformed-frame substitution count.</returns>
    private static SfdConvertResult RunFfmpegPipeline(
        string ffmpeg, string args, StrStreamReader reader, StrStreamMetadata metadata,
        string outputPath, IProgress<double>? progress, CancellationToken cancellationToken, out bool encoderRetired)
    {
        encoderRetired = true;
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var stderrOutput = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                stderrOutput.AppendLine(e.Data);
            }
        };

        // Register cancellation to kill the process if it's still running
        using var processKillRegistration = cancellationToken.Register(static state =>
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
                /* process may have already exited */
            }
        }, process);

        var started = false;
        SfdConvertResult result;
        try
        {
            started = process.Start();
            encoderRetired = !started;
            process.BeginErrorReadLine();
            result = CompleteFfmpegPipeline(process, reader, metadata, stderrOutput,
                outputPath, progress, cancellationToken);
        }
        catch (Exception error)
        {
            // Preserve the original read, decoder, progress, or process failure for the caller.
            result = new SfdConvertResult { ErrorMessage = error.Message };
        }

        if (started)
        {
            encoderRetired = RetireEncoder(process);
        }

        return result;
    }

    /// <summary>Writes successive frames and obtains the encoder result before its owner retires the process.</summary>
    /// <param name="process">The started owned encoder with redirected input and diagnostics.</param>
    /// <param name="reader">The borrowed source reader.</param><param name="metadata">The counted frames and first dimensions.</param>
    /// <param name="stderrOutput">The existing asynchronous diagnostic capture.</param><param name="outputPath">The requested output.</param>
    /// <param name="progress">Receives completed-frame progress.</param><param name="cancellationToken">Stops reads and encoding.</param>
    /// <returns>The original success or failure result, without deleting any files still used by the child.</returns>
    private static SfdConvertResult CompleteFfmpegPipeline(Process process, StrStreamReader reader,
        StrStreamMetadata metadata, StringBuilder stderrOutput, string outputPath,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        PipeFrames(process.StandardInput.BaseStream, reader, metadata,
            progress, cancellationToken, out var cancelled, out var blackFrames);
        if (cancelled || cancellationToken.IsCancellationRequested)
        {
            return new SfdConvertResult { ErrorMessage = "Cancelled" };
        }

        try
        {
            process.StandardInput.BaseStream.Close();
        }
        catch
        {
            /* pipe may already be broken */
        }

        if (!process.WaitForExit(60_000))
        {
            return new SfdConvertResult { ErrorMessage = "ffmpeg timed out while completing conversion" };
        }

        // Pipe break with exit code 0 is normal when -shortest ends encoding early
        if (process.ExitCode != 0)
        {
            var lastLine = stderrOutput.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault()?.Trim();
            return new SfdConvertResult
            {
                ErrorMessage = lastLine ?? $"ffmpeg exited with code {process.ExitCode}"
            };
        }

        return new SfdConvertResult
        {
            Success = true,
            OutputPath = outputPath,
            BlackFramesSubstituted = blackFrames
        };
    }

    /// <summary>Closes the encoder input and confirms child termination before scratch files are released.</summary>
    /// <param name="process">The exact process successfully started by this conversion.</param>
    /// <returns>True only when exit is confirmed within the two-second cleanup grace.</returns>
    /// <remarks>Failure leaves scratch/output intact and does not replace the conversion's original error.</remarks>
    private static bool RetireEncoder(Process process)
    {
        try
        {
            process.StandardInput.BaseStream.Close();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // A broken or already closed pipe does not prevent waiting for the child.
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException)
        {
            // Cancellation or normal exit may win the race with Kill; confirm exit independently below.
        }

        try
        {
            return process.WaitForExit(2_000);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException)
        {
            return false;
        }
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

    private static void TryDeleteFile(string? path)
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
