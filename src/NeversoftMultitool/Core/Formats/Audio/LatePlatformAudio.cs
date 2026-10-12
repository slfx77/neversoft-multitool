using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Strict content gate and WAV conversion for Project 8 / Proving Ground
///     <c>.wav.ps3</c> and <c>.wav.xen</c> assets. The former is either one raw
///     MPEG-Layer-III stream or a complete FSB3.1 bank; the latter is the
///     game's exact legacy RIFF/XMA1-with-seek-table dialect.
/// </summary>
public static class LatePlatformAudio
{
    private const string Ps3Suffix = ".wav.ps3";
    private const string XenSuffix = ".wav.xen";
    private const int XmaHeaderSize = 60;
    private const int XmaPacketSize = 2048;

    /// <summary>Identifies the exact private encoded input retained after failed processing or cleanup.</summary>
    internal const string PreparedInputPathDataKey = "LatePlatformAudio.PreparedInputPath";

    public static bool HasSupportedFileName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var name = Path.GetFileName(path);
        return name.EndsWith(Ps3Suffix, StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(XenSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads strict compound-name audio metadata from an owned file cursor without buffering the payload.</summary>
    /// <param name="inputPath">The original path, including its compound platform suffix.</param>
    /// <param name="cancellationToken">Cancels opening and every metadata inspection boundary.</param>
    /// <returns>The original supported layout and timeline, or null for unsupported input or ordinary file-access failure.</returns>
    /// <exception cref="OperationCanceledException">The caller's probe lifetime is canceled.</exception>
    public static LatePlatformAudioProbeResult? Probe(string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.OpenRead(inputPath);
            return Probe(inputPath, new LatePlatformAudioReader(stream, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Inspects the original complete bytes through the same strict parser used by source-backed metadata.</summary>
    /// <param name="fileName">The original filename carrying the compound platform suffix.</param>
    /// <param name="data">Borrowed complete bytes, which remain unchanged.</param>
    /// <param name="cancellationToken">Cancels the strict unit-by-unit inspection.</param>
    /// <returns>The original layout and nullable timeline, or null for unsupported names or framing.</returns>
    /// <exception cref="ArgumentNullException">The byte array is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's probe lifetime is canceled.</exception>
    public static LatePlatformAudioProbeResult? Probe(
        string fileName, byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        return Probe(fileName, new LatePlatformAudioReader(data, cancellationToken), cancellationToken);
    }

    /// <summary>Probes an original asset cursor without acquiring or disposing its source or archive lease.</summary>
    /// <param name="source">The original occurrence retained by its caller through cursor and failed-cleanup retirement.</param>
    /// <param name="cancellationToken">Cancels opening, bounded snapshot preparation and strict metadata inspection.</param>
    /// <returns>The original strict layout and nullable timeline, or null for malformed or unsupported framing.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <exception cref="IOException">Source access, snapshot preparation or owned-cursor retirement fails.</exception>
    /// <remarks>Seekable inputs borrow Shared's bounded range; forward-only inputs use its bounded temporary snapshot.
    /// Failed input retirement retains the existing AudioSourceInput markers and must finish before the outer source lease retires.</remarks>
    public static LatePlatformAudioProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AudioSourceInput.Execute(source, stream =>
            Probe(source.EntryName, new LatePlatformAudioReader(stream, cancellationToken), cancellationToken), cancellationToken);
    }

    /// <summary>Preserves the existing Audio-tab labels without inferring a codec from the filename alone.</summary>
    /// <param name="probe">The strict metadata result, or null when no supported content was admitted.</param>
    /// <returns>The unchanged PS3 MP3, PS3 FSB3, XMA1 or Unknown label.</returns>
    internal static string GetFormatDisplay(LatePlatformAudioProbeResult? probe) => probe?.Kind switch
    {
        LatePlatformAudioKind.Ps3MpegLayer3 => "PS3 MP3",
        LatePlatformAudioKind.Ps3Fsb3 => "PS3 FSB3",
        LatePlatformAudioKind.Xbox360Xma1 => "XMA1",
        _ => "Unknown"
    };

    /// <summary>Dispatches borrowed metadata input while retaining the existing signed-length limit.</summary>
    /// <param name="fileName">The original compound filename.</param>
    /// <param name="input">Borrowed bytes or a normalized cursor.</param>
    /// <param name="cancellationToken">The original probe lifetime.</param>
    /// <returns>The strict layout, or null for unsupported names, lengths or framing.</returns>
    private static LatePlatformAudioProbeResult? Probe(string fileName, LatePlatformAudioReader input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.Length is < 0 or > int.MaxValue)
        {
            return null;
        }
        var leaf = Path.GetFileName(fileName);
        if (leaf.EndsWith(Ps3Suffix, StringComparison.OrdinalIgnoreCase))
        {
            Span<byte> magic = stackalloc byte[4];
            return input.TryRead(0, magic) && magic.SequenceEqual("FSB3"u8)
                ? ProbePs3Fsb3(input, cancellationToken)
                : ProbeMpegLayer3(input, 0, (int)input.Length, false, out _, cancellationToken);
        }

        return leaf.EndsWith(XenSuffix, StringComparison.OrdinalIgnoreCase)
            ? ProbeXma1(input, cancellationToken)
            : null;
    }

    public static AudioConvertResult ConvertToWav(
        string inputPath,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertToWav(inputPath, outputStem, outputDirectory, null, cancellationToken);
    }

    /// <summary>Keeps path admission and legacy direct MP3/XMA processing on their original boundaries.</summary>
    /// <param name="inputPath">The original physical file.</param>
    /// <param name="outputStem">The unchanged output stem.</param>
    /// <param name="outputDirectory">The original destination.</param>
    /// <param name="transcoder">The existing optional final PCM decoder seam.</param>
    /// <param name="cancellationToken">The original conversion token.</param>
    /// <returns>The original ordinary result, with newly owned FSB retirement failures propagated.</returns>
    internal static AudioConvertResult ConvertToWav(string inputPath, string outputStem, string outputDirectory,
        AudioPcmTranscoder? transcoder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ownsFsbInput = false;
        try
        {
            var probe = Probe(inputPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (probe == null)
            {
                return NotThisFormat();
            }

            // Keep the strict FSB gate and unwrap its MPEG subtype through a bounded source range.
            if (probe.Kind == LatePlatformAudioKind.Ps3Fsb3)
            {
                ownsFsbInput = true;
                return ConvertSourceToWav(new FileSystemAssetSource(inputPath), Path.GetFileName(inputPath),
                    outputStem, outputDirectory, transcoder, cancellationToken);
            }

            return StrictFfmpegAudioConverter.ConvertPath(
                inputPath,
                outputStem,
                outputDirectory,
                probe.SampleRate!.Value,
                probe.Channels!.Value,
                GetLayoutName(probe.Kind), transcoder, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && (!ownsFsbInput
                                   || (!AudioProcessRetirement.HasRetirement(ex)
                                       && ex.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey] is null
                                       && AudioSourceInput.GetRetirement(ex) is null)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    public static AudioConvertResult ConvertToWav(
        byte[] data,
        string fileName,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertToWav(data, fileName, outputStem, outputDirectory, null, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        byte[] data,
        string fileName,
        string outputStem,
        string outputDirectory,
        AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        var probe = Probe(fileName, data, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (probe == null)
        {
            return NotThisFormat();
        }

        var stagedData = data;
        var stagedExtension = probe.Kind switch
        {
            LatePlatformAudioKind.Ps3MpegLayer3 => ".mp3",
            LatePlatformAudioKind.Ps3Fsb3 => ".fsb",
            _ => ".xma"
        };
        if (probe is { Kind: LatePlatformAudioKind.Ps3Fsb3, CodecName: "MPEG Layer III" })
        {
            stagedData = ExtractFsbMpegPayload(data, cancellationToken);
            stagedExtension = ".mp3";
        }

        return StrictFfmpegAudioConverter.ConvertBytes(
            stagedData,
            stagedExtension,
            outputStem,
            outputDirectory,
            probe.SampleRate!.Value,
            probe.Channels!.Value,
            GetLayoutName(probe.Kind),
            transcoder, cancellationToken);
    }

    /// <summary>Converts an original source through bounded encoded staging without materializing its complete payload.</summary>
    /// <param name="source">The original occurrence retained by its caller through any failed input retirement.</param>
    /// <param name="fileName">The original compound filename used by the strict content gate.</param>
    /// <param name="outputStem">The unchanged planned filename stem.</param>
    /// <param name="outputDirectory">The existing destination and caller-owned private staging directory.</param>
    /// <param name="cancellationToken">Cancels preparation, decoding and publication using the original caller token.</param>
    /// <returns>The original skipped, successful or ordinary decoder/output failure result.</returns>
    /// <exception cref="IOException">Source access or owned-input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller lifetime is canceled.</exception>
    /// <remarks>This synchronous adapter runs on existing background workers or CLI callers. AudioSourceInput owns
    /// the cursor or bounded snapshot; the caller retains its source lease. Marked processes and failed cleanup retain
    /// the exact private input ahead of that source lease until explicit retirement succeeds.</remarks>
    public static AudioConvertResult ConvertSourceToWav(AssetSource source, string fileName, string outputStem,
        string outputDirectory, CancellationToken cancellationToken = default)
    {
        return ConvertSourceToWav(source, fileName, outputStem, outputDirectory, null, cancellationToken);
    }

    /// <summary>Exposes the existing final PCM decoder seam while retaining bounded source and staged-input ownership.</summary>
    /// <param name="source">The borrowed original occurrence.</param>
    /// <param name="fileName">The original strict-admission filename.</param>
    /// <param name="outputStem">The planned output stem.</param>
    /// <param name="outputDirectory">The destination and private staging area.</param>
    /// <param name="transcoder">The existing optional decoder callback; null uses the owning FFmpeg runner.</param>
    /// <param name="cancellationToken">The original preparation and decoding lifetime.</param>
    /// <returns>The unchanged decoder result after all immediately eligible inputs retire.</returns>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string fileName, string outputStem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken)
    {
        return AudioSourceInput.Execute(source, input => ConvertBorrowedInput(input, fileName, outputStem,
            outputDirectory, transcoder, cancellationToken), cancellationToken);
    }

    /// <summary>Stages exactly the admitted raw stream, complete IMA bank or unpadded FSB MPEG range.</summary>
    /// <param name="input">The readable zero-based cursor whose owner remains retained by AudioSourceInput.</param>
    /// <param name="fileName">The original compound filename.</param>
    /// <param name="outputStem">The unchanged output stem.</param>
    /// <param name="outputDirectory">The caller-owned destination and scratch area.</param>
    /// <param name="transcoder">The existing decoder seam.</param>
    /// <param name="cancellationToken">Cancels preparation and strict publication.</param>
    /// <returns>The original supported conversion result, with completed outputs preserved on cleanup failure.</returns>
    /// <remarks>The private file is adopted before copying. Shared's staging helpers do not yet expose a retryable
    /// owner when their internal partial-file cleanup fails; the bounded BCL copy retains that exact owner here.</remarks>
    private static AudioConvertResult ConvertBorrowedInput(Stream input, string fileName, string outputStem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken)
    {
        TransactionalTemporaryFile? prepared = null;
        FileStream? writer = null;
        string? preparedPath = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        var propagateFailure = false;
        var writerCloseAttempted = false;
        try
        {
            var reader = new LatePlatformAudioReader(input, cancellationToken);
            var probe = Probe(fileName, reader, cancellationToken);
            if (probe is null)
            {
                return NotThisFormat();
            }
            var offset = 0;
            var length = (int)input.Length;
            var extension = probe.Kind switch
            {
                LatePlatformAudioKind.Ps3MpegLayer3 => ".mp3",
                LatePlatformAudioKind.Ps3Fsb3 => ".fsb",
                _ => ".xma"
            };
            if (probe is { Kind: LatePlatformAudioKind.Ps3Fsb3, CodecName: "MPEG Layer III" })
            {
                Span<byte> headerSize = stackalloc byte[sizeof(uint)];
                if (!reader.TryRead(8, headerSize))
                {
                    throw new InvalidDataException("Invalid FSB3 MPEG payload");
                }
                offset = 24 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(headerSize));
                if (ProbeMpegLayer3(reader, offset, length - offset, true, out length, cancellationToken) is null)
                {
                    throw new InvalidDataException("Invalid FSB3 MPEG payload");
                }
                extension = ".mp3";
            }

            var outputPath = ValidateOutputPath(outputStem, outputDirectory);
            using var range = new BorrowedReadOnlyRangeStream(input, offset, length, cancellationToken);
            RejectInputCopy(outputPath, range, cancellationToken);
            range.Position = 0;
            Directory.CreateDirectory(outputDirectory);
            preparedPath = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}{extension}");
            prepared = new TransactionalTemporaryFile(preparedPath);
            writer = new FileStream(preparedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            range.CopyToAsync(writer, 65536, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
            if (writer.Length != length)
            {
                throw new EndOfStreamException("Compressed audio input ended before its admitted extent.");
            }
            writer.FlushAsync(cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
            writerCloseAttempted = true;
            CloseWriterAsync(writer).GetAwaiter().GetResult();
            writer = null;
            cancellationToken.ThrowIfCancellationRequested();
            result = StrictFfmpegAudioConverter.ConvertPath(preparedPath, outputStem, outputDirectory,
                probe.SampleRate!.Value, probe.Channels!.Value, GetLayoutName(probe.Kind), transcoder, cancellationToken);
        }
        catch (Exception error)
        {
            failure = cancellationToken.IsCancellationRequested && error is not OperationCanceledException
                ? AudioProcessRetirement.TranslateCancellation(error, cancellationToken) : error;
            propagateFailure = failure is OperationCanceledException || AudioProcessRetirement.HasRetirement(failure)
                || failure.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey] is not null;
            result = new AudioConvertResult { ErrorMessage = error.Message };
        }

        IAsyncDisposable? inputOwner = prepared;
        var inputRetirementFailed = false;
        if (writer is not null)
        {
            if (writerCloseAttempted)
            {
                inputOwner = prepared is null ? writer : new MediaInputOwner(writer, prepared);
                inputRetirementFailed = true;
                propagateFailure = true;
            }
            else
            {
                try
                {
                    CloseWriterAsync(writer).GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    failure = AttachInputCleanupFailure(failure, cleanup);
                    propagateFailure = true;
                    inputOwner = prepared is null ? writer : new MediaInputOwner(writer, prepared);
                    inputRetirementFailed = true;
                }
            }
        }
        if (inputOwner is not null && failure is not null && AudioProcessRetirement.RetainPrerequisite(failure, inputOwner))
        {
            failure.Data[PreparedInputPathDataKey] = preparedPath;
            inputOwner = null;
        }
        if (inputOwner is not null)
        {
            if (inputRetirementFailed)
            {
                failure!.Data[StreamingMediaProcess.RetirementDataKey] = inputOwner;
                failure.Data[PreparedInputPathDataKey] = preparedPath;
            }
            else
            {
                try
                {
                    inputOwner.DisposeAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    failure = AttachInputCleanupFailure(failure, cleanup);
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = inputOwner;
                    failure.Data[PreparedInputPathDataKey] = preparedPath;
                    propagateFailure = true;
                }
            }
        }
        if (failure is not null && propagateFailure)
        {
            if (result is not null)
            {
                failure.Data["AudioSourceInput.OperationResult"] = result;
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result ?? throw new InvalidOperationException("Source audio conversion returned no result.");
    }

    /// <summary>Keeps the existing strict converter's output-stem validation before creating private scratch.</summary>
    /// <param name="outputStem">The original filename stem.</param>
    /// <param name="outputDirectory">The original output directory.</param>
    /// <returns>The planned WAV path.</returns>
    /// <exception cref="ArgumentException">The stem is blank or contains path components or invalid filename characters.</exception>
    private static string ValidateOutputPath(string outputStem, string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputStem) || outputStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !Path.GetFileName(outputStem).Equals(outputStem, StringComparison.Ordinal))
        {
            throw new ArgumentException("Output stem must be a non-empty file-name stem without path components.", nameof(outputStem));
        }
        return Path.Combine(outputDirectory, outputStem + ".wav");
    }

    /// <summary>Retains the byte converter's exact alias diagnostic through a bounded comparison of selected encoded bytes.</summary>
    /// <param name="outputPath">The existing final output entry, if any.</param>
    /// <param name="input">The borrowed selected range, which is rewound by its caller before staging.</param>
    /// <param name="cancellationToken">Cancels each bounded comparison.</param>
    /// <exception cref="InvalidDataException">The existing output is byte-identical to the protected compressed input.</exception>
    private static void RejectInputCopy(string outputPath, Stream input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length != input.Length)
        {
            return;
        }
        using var existing = File.OpenRead(outputPath);
        var buffers = new byte[2 * 65536];
        var first = buffers.AsSpan(0, 65536);
        var second = buffers.AsSpan(65536);
        for (long offset = 0; offset < input.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = (int)Math.Min(first.Length, input.Length - offset);
            existing.ReadExactly(first[..length]);
            input.ReadExactly(second[..length]);
            if (!first[..length].SequenceEqual(second[..length]))
            {
                return;
            }
            offset += length;
        }
        throw new InvalidDataException("output path is byte-identical to the protected compressed audio input");
    }

    /// <summary>Awaits one fresh private-writer retirement attempt without reusing a consumed ValueTask.</summary>
    /// <param name="writer">The exact staged-input writer retained until its close succeeds.</param>
    /// <returns>Completion after that close settles, preserving its original failure identity.</returns>
    /// <exception cref="IOException">Closing or flushing the owned writer fails.</exception>
    private static async Task CloseWriterAsync(FileStream writer)
    {
        await writer.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Preserves a primary failure while retaining an independent cleanup diagnostic.</summary>
    /// <param name="primary">The earlier source, decoder or cancellation error.</param>
    /// <param name="cleanup">The failure retiring an exact private prerequisite.</param>
    /// <returns>The original primary, or the first cleanup failure when no earlier error exists.</returns>
    private static Exception AttachInputCleanupFailure(Exception? primary, Exception cleanup)
    {
        if (primary is null)
        {
            return cleanup;
        }
        primary.Data["LatePlatformAudio.InputCleanupFailure"] = cleanup;
        return primary;
    }

    /// <summary>Inspects complete MPEG Layer III bytes using the unchanged strict platform gate.</summary>
    /// <param name="data">Borrowed bytes without ID3 tags or arbitrary leading/trailing data.</param>
    /// <param name="cancellationToken">Cancels every frame inspection.</param>
    /// <returns>The original frame count and encoded timeline, or null for unsupported framing.</returns>
    internal static LatePlatformAudioProbeResult? ProbeMpegLayer3(
        ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        return ProbeMpegLayer3(data, false, out _, cancellationToken);
    }

    /// <summary>Preserves the byte-based FSB payload and padding contract without copying its span.</summary>
    /// <param name="data">The complete MPEG payload span.</param>
    /// <param name="allowFsbAlignmentPadding">Whether the original FSB-only zero-tail rule applies.</param>
    /// <param name="contentLength">Receives the complete MPEG extent before accepted FSB padding.</param>
    /// <param name="cancellationToken">Cancels every frame inspection.</param>
    /// <returns>The original MPEG layout and timeline, or null for invalid framing.</returns>
    private static LatePlatformAudioProbeResult? ProbeMpegLayer3(
        ReadOnlySpan<byte> data,
        bool allowFsbAlignmentPadding,
        out int contentLength,
        CancellationToken cancellationToken)
    {
        return ProbeMpegLayer3(new LatePlatformAudioReader(data, cancellationToken), 0, data.Length,
            allowFsbAlignmentPadding, out contentLength, cancellationToken);
    }

    /// <summary>Walks MPEG headers and complete frame extents without reading uninterpreted frame bodies.</summary>
    /// <param name="input">The original borrowed bytes or seekable cursor.</param>
    /// <param name="offset">The start of the complete raw stream or FSB payload.</param>
    /// <param name="length">The original signed-length payload extent.</param>
    /// <param name="allowFsbAlignmentPadding">Whether up to fifteen trailing zero bytes may align an FSB payload.</param>
    /// <param name="contentLength">Receives the original unpadded MPEG length on successful admission.</param>
    /// <param name="cancellationToken">Cancels each frame or tail inspection.</param>
    /// <returns>The original layout and encoded timeline, or null for unsupported framing.</returns>
    private static LatePlatformAudioProbeResult? ProbeMpegLayer3(LatePlatformAudioReader input, long offset, int length,
        bool allowFsbAlignmentPadding, out int contentLength, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        contentLength = 0;
        var position = 0;
        var frameCount = 0;
        var sampleRate = 0;
        var channels = 0;
        var version = -1;
        var samplesPerFrame = 0;
        Span<byte> headerBytes = stackalloc byte[sizeof(uint)];
        Span<byte> tailBytes = stackalloc byte[15];

        while (position < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = length - position;
            if (allowFsbAlignmentPadding
                && length % 16 == 0
                && remaining <= 15
                && input.TryRead(offset + position, tailBytes[..remaining])
                && tailBytes[..remaining].IndexOfAnyExcept((byte)0) < 0)
            {
                contentLength = position;
                position = length;
                break;
            }

            if (remaining < sizeof(uint) || !input.TryRead(offset + position, headerBytes))
            {
                return null;
            }

            var header = BinaryPrimitives.ReadUInt32BigEndian(headerBytes);
            if ((header & 0xffe00000U) != 0xffe00000U)
            {
                return null;
            }

            var currentVersion = (int)((header >> 19) & 0x3);
            var layer = (int)((header >> 17) & 0x3);
            var bitrateIndex = (int)((header >> 12) & 0xf);
            var sampleRateIndex = (int)((header >> 10) & 0x3);
            var padding = (int)((header >> 9) & 0x1);
            var channelMode = (int)((header >> 6) & 0x3);
            var emphasis = (int)(header & 0x3);
            if (currentVersion == 1
                || layer != 1
                || bitrateIndex is 0 or 15
                || sampleRateIndex == 3
                || emphasis == 2)
            {
                return null;
            }

            var currentSampleRate = GetMpegSampleRate(currentVersion, sampleRateIndex);
            var currentChannels = channelMode == 3 ? 1 : 2;
            var bitrate = GetLayer3Bitrate(currentVersion, bitrateIndex);
            var currentSamplesPerFrame = currentVersion == 3 ? 1152 : 576;
            var coefficient = currentVersion == 3 ? 144 : 72;
            var frameLength = checked(coefficient * bitrate * 1000 / currentSampleRate + padding);
            if (frameLength < 4 || frameLength > remaining)
            {
                return null;
            }

            if (frameCount == 0)
            {
                version = currentVersion;
                sampleRate = currentSampleRate;
                channels = currentChannels;
                samplesPerFrame = currentSamplesPerFrame;
            }
            else if (currentVersion != version
                     || currentSampleRate != sampleRate
                     || currentChannels != channels)
            {
                return null;
            }

            position += frameLength;
            frameCount++;
        }

        // The corpus minimum is three complete frames. Requiring that measured
        // floor avoids claiming short sync-like data as a raw MP3 stream.
        if (position != length || frameCount < 3)
        {
            return null;
        }

        if (contentLength == 0)
        {
            contentLength = length;
        }

        var encodedSamples = checked((long)frameCount * samplesPerFrame);
        return new LatePlatformAudioProbeResult(
            LatePlatformAudioKind.Ps3MpegLayer3,
            sampleRate,
            channels,
            encodedSamples / (double)sampleRate,
            frameCount,
            encodedSamples,
            null,
            "MPEG Layer III");
    }

    /// <summary>Preserves strict single-sample FSB3 byte admission without copying its payload.</summary>
    /// <param name="data">Borrowed complete bank bytes.</param>
    /// <param name="cancellationToken">Cancels MPEG frames or IMA block-state inspection.</param>
    /// <returns>The original codec and authored timeline, or null for unsupported framing.</returns>
    internal static LatePlatformAudioProbeResult? ProbePs3Fsb3(
        ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        return ProbePs3Fsb3(new LatePlatformAudioReader(data, cancellationToken), cancellationToken);
    }

    /// <summary>Inspects strict FSB3 headers and codec-state ranges without materializing encoded audio.</summary>
    /// <param name="input">Borrowed complete bytes or a normalized cursor.</param>
    /// <param name="cancellationToken">The original per-unit cancellation lifetime.</param>
    /// <returns>The original single-sample codec and timeline, or null for unsupported framing.</returns>
    private static LatePlatformAudioProbeResult? ProbePs3Fsb3(LatePlatformAudioReader input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int mainHeaderSize = 24;
        const int minimumSampleHeaderSize = 80;
        Span<byte> mainHeader = stackalloc byte[mainHeaderSize];
        if (input.Length < mainHeaderSize + minimumSampleHeaderSize + 4
            || !input.TryRead(0, mainHeader)
            || !mainHeader[..4].SequenceEqual("FSB3"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(mainHeader[4..8]) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(mainHeader[16..20]) != 0x00030001
            || BinaryPrimitives.ReadUInt32LittleEndian(mainHeader[20..24]) != 0)
        {
            return null;
        }

        var headerSectionSize = BinaryPrimitives.ReadUInt32LittleEndian(mainHeader[8..12]);
        var encodedSize = BinaryPrimitives.ReadUInt32LittleEndian(mainHeader[12..16]);
        if (headerSectionSize is not 80 and not 88
            || encodedSize == 0
            || mainHeaderSize + (long)headerSectionSize + encodedSize != input.Length)
        {
            return null;
        }

        Span<byte> sampleHeader = stackalloc byte[88];
        var header = sampleHeader[..(int)headerSectionSize];
        if (!input.TryRead(mainHeaderSize, header))
        {
            return null;
        }
        // FSB3 stores the 80-byte base sample-header size here; codec-specific
        // extension bytes are counted only by the bank's aggregate header size.
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[..2]) != minimumSampleHeaderSize
            || !HasSafeFsbName(header[2..32]))
        {
            return null;
        }

        var decodedSamples = BinaryPrimitives.ReadUInt32LittleEndian(header[32..36]);
        var sampleEncodedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[36..40]);
        var loopStart = BinaryPrimitives.ReadUInt32LittleEndian(header[40..44]);
        var loopEnd = BinaryPrimitives.ReadUInt32LittleEndian(header[44..48]);
        var mode = BinaryPrimitives.ReadUInt32LittleEndian(header[48..52]);
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(header[52..56]);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(header[62..64]);
        if (decodedSamples == 0
            || sampleEncodedSize != encodedSize
            || loopStart > loopEnd
            || loopEnd >= decodedSamples
            || sampleRate is not 22_050 and not 24_000 and not 44_100 and not 48_000
            || channels is not 1 and not 2
            || BinaryPrimitives.ReadUInt16LittleEndian(header[56..58]) != 255
            || BinaryPrimitives.ReadInt16LittleEndian(header[58..60]) != 128
            || BinaryPrimitives.ReadUInt16LittleEndian(header[60..62]) != 255
            || !BinaryPrimitives.ReadSingleLittleEndian(header[64..68]).Equals(1f)
            || !BinaryPrimitives.ReadSingleLittleEndian(header[68..72]).Equals(10_000f)
            || BinaryPrimitives.ReadInt32LittleEndian(header[72..76]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(header[76..78]) != 0
            || BinaryPrimitives.ReadInt16LittleEndian(header[78..80]) != 0)
        {
            return null;
        }

        var payloadOffset = mainHeaderSize + (int)headerSectionSize;
        string codecName;
        int unitCount;
        if (mode is 0x00000220 or 0x00000240)
        {
            if (headerSectionSize != 88
                || header[80..88].IndexOfAnyExcept((byte)0) >= 0)
            {
                return null;
            }

            var mp3 = ProbeMpegLayer3(
                input, payloadOffset, (int)encodedSize,
                true,
                out _, cancellationToken);
            if (mp3 == null
                || mp3.SampleRate != sampleRate
                || mp3.Channels != channels
                || channels != (mode == 0x00000240 ? 2 : 1))
            {
                return null;
            }

            codecName = "MPEG Layer III";
            unitCount = mp3.FrameOrPacketCount;
        }
        else if (mode is 0x00400020 or 0x00400040)
        {
            if (headerSectionSize != 80
                || channels != (mode == 0x00400040 ? 2 : 1))
            {
                return null;
            }

            var blockSize = checked(36 * channels);
            var blockCount = checked(((long)decodedSamples + 63) / 64);
            if (blockCount * blockSize != encodedSize)
            {
                return null;
            }

            Span<byte> state = stackalloc byte[4];
            for (var blockOffset = 0; blockOffset < (int)encodedSize; blockOffset += blockSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var channel = 0; channel < channels; channel++)
                {
                    var stateOffset = payloadOffset + blockOffset + channel * 4;
                    if (!input.TryRead(stateOffset, state) || state[2] > 88 || state[3] != 0)
                    {
                        return null;
                    }
                }
            }

            codecName = "IMA ADPCM";
            unitCount = checked((int)blockCount);
        }
        else
        {
            return null;
        }

        return new LatePlatformAudioProbeResult(
            LatePlatformAudioKind.Ps3Fsb3,
            sampleRate,
            channels,
            decodedSamples / (double)sampleRate,
            unitCount,
            decodedSamples,
            null,
            codecName);
    }

    /// <summary>Preserves the strict RIFF/XMA1 byte gate without copying its packet payload.</summary>
    /// <param name="data">Borrowed complete RIFF bytes.</param>
    /// <param name="cancellationToken">Cancels every packet and seek-table inspection.</param>
    /// <returns>The original layout with intentionally unknown duration, or null for unsupported framing.</returns>
    internal static LatePlatformAudioProbeResult? ProbeXma1(
        ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        return ProbeXma1(new LatePlatformAudioReader(data, cancellationToken), cancellationToken);
    }

    /// <summary>Inspects exact legacy XMA1 headers, packet states and seek words through bounded ranges.</summary>
    /// <param name="input">Borrowed complete bytes or a normalized cursor.</param>
    /// <param name="cancellationToken">The original per-packet cancellation lifetime.</param>
    /// <returns>The original layout without inventing a terminal sample count, or null for invalid framing.</returns>
    private static LatePlatformAudioProbeResult? ProbeXma1(LatePlatformAudioReader input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> header = stackalloc byte[XmaHeaderSize];
        if (input.Length < XmaHeaderSize + XmaPacketSize + 12
            || !input.TryRead(0, header)
            || !header[..4].SequenceEqual("RIFF"u8)
            || (long)BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) + 8 != input.Length
            || !header[8..12].SequenceEqual("WAVE"u8)
            || !header[12..16].SequenceEqual("fmt "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]) != 32
            || BinaryPrimitives.ReadUInt16LittleEndian(header[20..22]) != 0x0165
            || BinaryPrimitives.ReadUInt16LittleEndian(header[22..24]) != 16
            || BinaryPrimitives.ReadUInt16LittleEndian(header[24..26]) != 0x10d6
            || BinaryPrimitives.ReadUInt16LittleEndian(header[26..28]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(header[28..30]) != 1
            || header[31] != 2)
        {
            return null;
        }

        var loopCount = header[30];
        var pseudoBytesPerSecond = BinaryPrimitives.ReadUInt32LittleEndian(header[32..36]);
        var sampleRate32 = BinaryPrimitives.ReadUInt32LittleEndian(header[36..40]);
        var loopStart = BinaryPrimitives.ReadUInt32LittleEndian(header[40..44]);
        var loopEnd = BinaryPrimitives.ReadUInt32LittleEndian(header[44..48]);
        var subframeData = header[48];
        var channels = header[49];
        var channelMask = BinaryPrimitives.ReadUInt16LittleEndian(header[50..52]);
        if (loopCount is not 0 and not 255
            || pseudoBytesPerSecond == 0
            || sampleRate32 is not 22_050 and not 44_100 and not 48_000
            || channels is not 1 and not 2
            || channelMask != 0
            || loopStart > loopEnd
            || (loopCount == 0 && (loopStart != 0 || loopEnd != 0 || subframeData != 0))
            || subframeData >> 4 > 3
            || (subframeData & 0xf) > 4)
        {
            return null;
        }

        if (!header[52..56].SequenceEqual("data"u8))
        {
            return null;
        }

        var encodedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[56..60]);
        if (encodedSize == 0 || encodedSize % XmaPacketSize != 0)
        {
            return null;
        }

        var dataEnd = XmaHeaderSize + (long)encodedSize;
        if (dataEnd + 12 > input.Length || dataEnd > int.MaxValue)
        {
            return null;
        }

        var packetCount = checked((int)(encodedSize / XmaPacketSize));
        var seekOffset = (int)dataEnd;
        Span<byte> seekHeader = stackalloc byte[16];
        if (!input.TryRead(seekOffset, seekHeader) || !seekHeader[..4].SequenceEqual("seek"u8))
        {
            return null;
        }

        var seekSize = BinaryPrimitives.ReadUInt32LittleEndian(seekHeader[4..8]);
        var expectedSeekSize = checked((packetCount + 2) * sizeof(uint));
        if (seekSize != expectedSeekSize
            || dataEnd + 8 + seekSize != input.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(seekHeader[8..12]) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(seekHeader[12..16]) != packetCount)
        {
            return null;
        }

        uint previousSeek = 0;
        Span<byte> word = stackalloc byte[sizeof(uint)];
        for (var packet = 0; packet < packetCount; packet++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var packetOffset = XmaHeaderSize + packet * XmaPacketSize;
            if (!input.TryRead(packetOffset, word) || (word[2] & 0x07) != 0 || word[3] != 0)
            {
                return null;
            }

            if (!input.TryRead(seekOffset + 16 + packet * sizeof(uint), word))
            {
                return null;
            }
            var seekValue = BinaryPrimitives.ReadUInt32LittleEndian(word);
            if (seekValue % 512 != 0
                || (packet == 0 && seekValue != 0)
                || (packet > 0 && seekValue < previousSeek))
            {
                return null;
            }

            previousSeek = seekValue;
        }

        // XMA1 stores cumulative positions at packet starts but no terminal
        // decoded-sample count, so exact duration is intentionally unavailable.
        return new LatePlatformAudioProbeResult(
            LatePlatformAudioKind.Xbox360Xma1,
            checked((int)sampleRate32),
            channels,
            null,
            packetCount,
            null,
            loopCount,
            "XMA1");
    }

    public static string GetSourceStem(string path)
    {
        var leaf = Path.GetFileName(path);
        if (leaf.EndsWith(Ps3Suffix, StringComparison.OrdinalIgnoreCase)
            || leaf.EndsWith(XenSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return leaf[..^Ps3Suffix.Length];
        }

        return Path.GetFileNameWithoutExtension(leaf);
    }

    private static int GetMpegSampleRate(int version, int index)
    {
        var baseRate = index switch
        {
            0 => 44_100,
            1 => 48_000,
            2 => 32_000,
            _ => throw new InvalidDataException("Reserved MPEG sample-rate index")
        };
        return version switch
        {
            3 => baseRate,
            2 => baseRate / 2,
            0 => baseRate / 4,
            _ => throw new InvalidDataException("Reserved MPEG version")
        };
    }

    private static int GetLayer3Bitrate(int version, int index)
    {
        ReadOnlySpan<int> mpeg1 =
            [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        ReadOnlySpan<int> mpeg2 =
            [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        return version == 3 ? mpeg1[index] : mpeg2[index];
    }

    private static string GetLayoutName(LatePlatformAudioKind kind)
    {
        return kind switch
        {
            LatePlatformAudioKind.Ps3MpegLayer3 => "PS3 MP3",
            LatePlatformAudioKind.Ps3Fsb3 => "PS3 FSB3",
            _ => "Xbox 360 XMA1"
        };
    }

    private static byte[] ExtractFsbMpegPayload(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        var headerSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]));
        var payload = data[(24 + headerSize)..];
        if (ProbeMpegLayer3(
                payload,
                true,
                out var contentLength, cancellationToken) == null)
        {
            throw new InvalidDataException("Invalid FSB3 MPEG payload");
        }

        return payload[..contentLength].ToArray();
    }

    private static bool HasSafeFsbName(ReadOnlySpan<byte> bytes)
    {
        var nullIndex = bytes.IndexOf((byte)0);
        var name = nullIndex >= 0 ? bytes[..nullIndex] : bytes;
        return !name.IsEmpty
               && name.IndexOfAnyInRange((byte)0, (byte)31) < 0;
    }

    private static AudioConvertResult NotThisFormat()
    {
        return new AudioConvertResult
        {
            Skipped = true,
            ErrorMessage = "Not an exact supported .wav.ps3/.wav.xen audio payload"
        };
    }
}
