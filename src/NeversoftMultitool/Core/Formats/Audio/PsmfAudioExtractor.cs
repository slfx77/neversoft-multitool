using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Losslessly demuxes the ATRAC3+ private stream carried by PSP PSMF/PMF
///     movies and wraps it as Sony OMA for ffmpeg. This class does not decode
///     ATRAC: ffmpeg remains the codec implementation.
/// </summary>
public static class PsmfAudioExtractor
{
    /// <summary>Identifies the exact private OMA file retained behind failed decoder retirement.</summary>
    internal const string PreparedInputPathDataKey = "PsmfAudioExtractor.PreparedInputPath";

    /// <summary>Identifies an independent private-input deletion failure without replacing the original error.</summary>
    internal const string InputCleanupDataKey = "PsmfAudioExtractor.InputCleanupFailure";

    private const int PsmfHeaderMinimumSize = 16;
    private const int OmaHeaderSize = 96;
    private const byte PackHeaderId = 0xBA;
    private const byte ProgramEndId = 0xB9;
    private const byte PrivateStream1Id = 0xBD;
    private const int StartCodePrefix = 0x000001;

    public static PsmfAudioProbeResult? Probe(string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.OpenRead(inputPath);
            var parsed = TryRead(stream, out var audio, out _, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return parsed ? audio.Metadata : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Probes one borrowed seekable PSMF cursor without retaining complete private-stream payloads.</summary>
    /// <param name="stream">The original readable, seekable input, consumed but left open.</param>
    /// <param name="cancellationToken">Cancels the complete bounded packet and frame walk.</param>
    /// <returns>The selected original metadata, video-only metadata, or null for ordinary malformed input.</returns>
    /// <exception cref="IOException">Original input access fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    internal static PsmfAudioProbeResult? Probe(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return TryRead(stream, out var audio, out _, cancellationToken: cancellationToken) ? audio.Metadata : null;
    }

    /// <summary>In-memory counterpart used for archive-backed PMF entries.</summary>
    public static PsmfAudioProbeResult? Probe(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        var parsed = TryRead(stream, out var audio, out _, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return parsed ? audio.Metadata : null;
    }

    /// <summary>Observes original packet timing and independently validated frame boundaries through the existing bounded demux walk.</summary>
    /// <param name="stream">The borrowed readable, seekable original input, consumed but left open.</param>
    /// <param name="packetObserver">Receives each private packet before its payload is appended to its channel.</param>
    /// <param name="accessUnitObserver">Receives complete valid frames with original header-start coordinates.</param>
    /// <param name="cancellationToken">Cancels bounded packet reads and frame processing.</param>
    /// <returns>The existing selected soundtrack or video-only metadata after complete format validation.</returns>
    /// <exception cref="ArgumentNullException">The input or either observer is null.</exception>
    /// <exception cref="InvalidDataException">The source fails the existing container, selection or frame validation.</exception>
    /// <exception cref="IOException">Original input access fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels the walk.</exception>
    /// <remarks>All channel observations remain provisional until successful return. Malformed timestamp fields are
    /// reported separately without changing legacy framing acceptance. Observer failures propagate unchanged;
    /// no packet-to-frame timestamp mapping, presentation window or decoder-priming policy is inferred.</remarks>
    internal static PsmfAudioProbeResult ReadTiming(Stream stream, Action<PsmfAudioPacketTiming> packetObserver,
        Action<PsmfAudioAccessUnit> accessUnitObserver, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(packetObserver);
        ArgumentNullException.ThrowIfNull(accessUnitObserver);
        if (!TryRead(stream, out var audio, out var error, packetObserver: packetObserver,
                accessUnitObserver: accessUnitObserver, cancellationToken: cancellationToken))
        {
            throw new InvalidDataException(error);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return audio.Metadata;
    }

    /// <summary>Qualifies original-container playback inventory during the existing bounded complete packet and ATRAC walk.</summary>
    /// <param name="stream">The borrowed readable, seekable original PSMF input, consumed but left open.</param>
    /// <param name="cancellationToken">Cancels fixed-size directory reads and bounded packet/frame processing.</param>
    /// <returns>An immutable original-layout candidate, unsupported inventory, or malformed-source finding.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original header, packet or frame access fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels inspection.</exception>
    /// <remarks>Eligibility requires matching declared and observed tracks. It does not establish Windows codec support
    /// or a custom-decoder clock. Legacy probing and OMA extraction do not enable these additional inventory checks.</remarks>
    internal static PsmfPlaybackInspection InspectForPlayback(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var inventory = new PsmfPlaybackInventory();
        var parsed = TryRead(stream, out var audio, out _, inventory: inventory, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return inventory.Complete(parsed ? audio.Metadata : null);
    }

    /// <summary>Reads original PMF soundtrack metadata without materializing the complete movie.</summary>
    /// <param name="source">The original asset retained by its caller through cursor or marked retirement.</param>
    /// <param name="cancellationToken">Cancels source preparation and the existing strict demux scan.</param>
    /// <returns>Original soundtrack metadata, a video-only result, or null for invalid or unsupported framing.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <exception cref="IOException">Source access, snapshot preparation or cursor retirement fails.</exception>
    /// <remarks>Seekable inputs skip video PES bodies. Forward-only inputs use Shared's bounded snapshot.
    /// The existing ATRAC parser remains unchanged. Failed input retirement retains its known owner;
    /// callers obtain it before releasing their original source lease.</remarks>
    public static PsmfAudioProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
            TryRead(input, out var audio, out _, cancellationToken: cancellationToken) ? audio.Metadata : null, cancellationToken);
    }

    /// <summary>Extracts a PMF's ATRAC3+ soundtrack as PCM16 WAV.</summary>
    public static AudioConvertResult ConvertToWav(
        string inputPath, string outputDirectory, CancellationToken cancellationToken = default)
    {
        return ConvertToWav(
            inputPath,
            Path.GetFileNameWithoutExtension(inputPath),
            outputDirectory, cancellationToken);
    }

    /// <summary>Path-backed conversion with an explicit collision-safe output stem.</summary>
    public static AudioConvertResult ConvertToWav(
        string inputPath,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertToWav(
            inputPath,
            null,
            outputStem,
            outputDirectory,
            null, cancellationToken);
    }

    /// <summary>Archive-backed conversion from PMF bytes.</summary>
    public static AudioConvertResult ConvertToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        return ConvertToWav(
            null,
            data,
            outputStem,
            outputDirectory,
            null, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        string inputPath,
        string outputStem,
        string outputDirectory,
        AudioPcmTranscoder transcoder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transcoder);
        return ConvertToWav(
            inputPath,
            null,
            outputStem,
            outputDirectory,
            transcoder, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        AudioPcmTranscoder transcoder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(transcoder);
        return ConvertToWav(
            null,
            data,
            outputStem,
            outputDirectory,
            transcoder, cancellationToken);
    }

    /// <summary>Demuxes one borrowed asset cursor without materializing the complete PMF movie.</summary>
    /// <param name="source">The original asset retained by its caller until conversion and marked retirement finish.</param>
    /// <param name="outputStem">The unchanged collision-safe soundtrack name.</param>
    /// <param name="outputDirectory">The existing destination for the private OMA input and final WAV.</param>
    /// <param name="cancellationToken">Cancels preparation, demuxing and strict decoding.</param>
    /// <returns>The existing success, skipped or ordinary failure result after owned input retirement.</returns>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <remarks>Seekable cursors skip video PES bodies. Forward-only cursors use the existing bounded Shared
    /// snapshot. ATRAC framing and codec selection remain unchanged. A marked failure retains process, OMA,
    /// then source prerequisites; callers obtain its retirement owner before releasing their source lease.</remarks>
    public static AudioConvertResult ConvertSourceToWav(AssetSource source, string outputStem,
        string outputDirectory, CancellationToken cancellationToken = default)
    {
        return ConvertSourceToWav(source, outputStem, outputDirectory, null, cancellationToken);
    }

    /// <summary>Runs the production source-backed PMF path with the existing deterministic PCM decoder seam.</summary>
    /// <param name="source">The borrowed original asset, never disposed by the conversion.</param>
    /// <param name="outputStem">The original planned soundtrack name.</param>
    /// <param name="outputDirectory">The original output destination.</param>
    /// <param name="transcoder">The existing decoder callback, or null for strict FFmpeg.</param>
    /// <param name="cancellationToken">The original preparation and decoding token.</param>
    /// <returns>The original validated audio result.</returns>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string outputStem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input => ConvertToWav(null, null, input, outputStem,
            outputDirectory, transcoder, cancellationToken), cancellationToken);
    }

    /// <summary>Keeps existing path and prepared-byte entry points on the same demux and publication implementation.</summary>
    /// <param name="inputPath">The original physical path, when supplied.</param>
    /// <param name="inputData">The original explicit byte payload, when supplied.</param>
    /// <param name="outputStem">The unchanged planned name.</param>
    /// <param name="outputDirectory">The original destination.</param>
    /// <param name="transcoder">The optional existing PCM decoder.</param>
    /// <param name="cancellationToken">The original job token.</param>
    /// <returns>The original conversion result after private-input retirement.</returns>
    private static AudioConvertResult ConvertToWav(
        string? inputPath,
        byte[]? inputData,
        string outputStem,
        string outputDirectory,
        AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken)
    {
        return ConvertToWav(inputPath, inputData, null, outputStem, outputDirectory, transcoder, cancellationToken);
    }

    /// <summary>Demuxes the selected original input and retains its private OMA file through decoder retirement.</summary>
    /// <param name="inputPath">The original physical path, or null for another input route.</param>
    /// <param name="inputData">Explicit prepared bytes, or null for another input route.</param>
    /// <param name="inputStream">The borrowed prepared source cursor, or null for a legacy path or payload.</param>
    /// <param name="outputStem">The original planned filename stem.</param>
    /// <param name="outputDirectory">The existing output directory.</param>
    /// <param name="transcoder">The existing optional decoder callback.</param>
    /// <param name="cancellationToken">The original demux, decoding and publication token.</param>
    /// <returns>The original result after all immediately retireable inputs are released.</returns>
    /// <remarks>Ordinary errors retain their result conventions. Failed retirement propagates its original
    /// exception and known owner instead of deleting an input still borrowed by a decoder.</remarks>
    private static AudioConvertResult ConvertToWav(string? inputPath, byte[]? inputData, Stream? inputStream,
        string outputStem, string outputDirectory, AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PsmfPreparedAudio? prepared = null;
        AudioConvertResult? result = null;
        Exception? failure = null;

        try
        {
            if (inputStream is not null)
            {
                prepared = PrepareAudio(inputStream, outputDirectory, cancellationToken);
            }
            else if (inputPath is not null)
            {
                using var stream = File.OpenRead(inputPath);
                prepared = PrepareAudio(stream, outputDirectory, cancellationToken);
            }
            else
            {
                using var stream = new MemoryStream(inputData!, writable: false);
                prepared = PrepareAudio(stream, outputDirectory, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (prepared is null)
            {
                result = new AudioConvertResult
                {
                    Skipped = true,
                    ErrorMessage = "PSMF contains no ATRAC3+ audio stream"
                };
            }
            else
            {
                result = StrictFfmpegAudioConverter.ConvertPath(
                    prepared.PreparedPath,
                    outputStem,
                    outputDirectory,
                    prepared.Metadata.SampleRate,
                    prepared.Metadata.Channels,
                    "PSMF ATRAC3+",
                    transcoder ?? StrictFfmpegAudioConverter.RunFfmpegWithXError, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException
                                   && !AudioProcessRetirement.HasRetirement(ex)
                                   && ex.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey] is null)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                failure = AudioProcessRetirement.TranslateCancellation(ex, cancellationToken);
            }
            else
            {
                result = new AudioConvertResult { ErrorMessage = ex.Message };
            }
        }
        catch (Exception ex)
        {
            failure = cancellationToken.IsCancellationRequested
                ? AudioProcessRetirement.TranslateCancellation(ex, cancellationToken)
                : ex;
        }

        if (prepared is not null)
        {
            failure = RetireOma(prepared, prepared.PreparedPath, failure, result);
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result!;
    }

    internal static bool TryWriteOma(
        string inputPath,
        string outputPath,
        out PsmfAudioProbeResult probe,
        out string error,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.OpenRead(inputPath);
            return TryWriteOma(stream, outputPath, out probe, out error, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            probe = PsmfAudioProbeResult.Empty;
            error = ex.Message;
            return false;
        }
    }

    internal static bool TryWriteOma(
        byte[] data,
        string outputPath,
        out PsmfAudioProbeResult probe,
        out string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        return TryWriteOma(stream, outputPath, out probe, out error, cancellationToken);
    }

    /// <summary>Validates one borrowed source before copying its selected ATRAC bodies into the existing OMA layout.</summary>
    /// <param name="stream">The borrowed readable, seekable original container, left open.</param>
    /// <param name="outputPath">The established output path; malformed or video-only inputs do not open it.</param>
    /// <param name="probe">The same selected original channel and complete frame metadata.</param>
    /// <param name="error">The existing ordinary format or operational diagnostic, or empty on success.</param>
    /// <param name="cancellationToken">Cancels both bounded passes and output writes.</param>
    /// <returns>The existing success result, including video-only input without an OMA file.</returns>
    /// <exception cref="OperationCanceledException">The original caller cancels the operation.</exception>
    internal static bool TryWriteOma(
        Stream stream,
        string outputPath,
        out PsmfAudioProbeResult probe,
        out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            probe = WriteOma(stream, outputPath, cancellationToken);
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            probe = PsmfAudioProbeResult.Empty;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Writes the existing OMA header and exact ATRAC bodies after complete bounded source validation.</summary>
    /// <param name="stream">The borrowed readable, seekable original PSMF cursor, consumed but left open.</param>
    /// <param name="outputPath">The caller-owned output path; malformed and video-only inputs do not open it.</param>
    /// <param name="cancellationToken">Cancels both bounded validation/copy passes and output writes.</param>
    /// <returns>The complete selected soundtrack metadata, or Empty for video-only input without an output file.</returns>
    /// <exception cref="InvalidDataException">The existing container/frame validation or second-pass identity check fails.</exception>
    /// <exception cref="IOException">Original source access, OMA writing or output retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels the operation.</exception>
    /// <remarks>The caller owns any partial output after failure. No timestamp, priming or presentation policy is added.</remarks>
    internal static PsmfAudioProbeResult WriteOma(Stream stream, string outputPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parsed = TryRead(stream, out var audio, out var error, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!parsed)
        {
            throw new InvalidDataException(error);
        }

        var probe = audio.Metadata;
        if (!probe.HasAudio)
        {
            return probe;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var parent = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None,
            4096, FileOptions.SequentialScan);
        WriteOmaHeader(output, audio.CodecParameters);
        if (!TryRead(stream, out var copied, out error, output, probe.PrivateStreamId,
                cancellationToken: cancellationToken) || copied != audio)
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "PSMF soundtrack changed between validation and OMA writing";
            }
            throw new InvalidDataException(error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return probe;
    }

    /// <summary>Owns one uniquely named compressed OMA preparation through retryable retirement without decoding PCM.</summary>
    /// <param name="stream">The borrowed readable, seekable original PSMF cursor, consumed but left open.</param>
    /// <param name="temporaryDirectory">The caller-selected directory for the private generated OMA input.</param>
    /// <param name="cancellationToken">Cancels validation, bounded copying and successful preparation admission.</param>
    /// <returns>The owning compressed input and original metadata, or null for video-only input without a created file.</returns>
    /// <exception cref="InvalidDataException">The original format validation or second-pass identity check fails.</exception>
    /// <exception cref="IOException">Original input access, preparation output or cleanup fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels preparation.</exception>
    /// <remarks>Failed cleanup retains the original failure, exact path and existing retirement marker.
    /// The returned owner contains no source cursor, original timestamps, decoded PCM or inferred trim policy.</remarks>
    internal static PsmfPreparedAudio? PrepareAudio(Stream stream, string temporaryDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(temporaryDirectory, $".nmt-psmf-{Guid.NewGuid():N}.oma");
        var owner = new TransactionalTemporaryFile(path);
        try
        {
            var metadata = WriteOma(stream, path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return metadata.HasAudio ? new PsmfPreparedAudio(path, metadata, owner) : null;
        }
        catch (Exception failure)
        {
            _ = RetireOma(owner, path, failure, null);
            throw;
        }
    }

    /// <summary>Walks declared PES boundaries and validates fragmented audio with fixed per-track framing state.</summary>
    /// <param name="stream">The original borrowed seekable cursor; video bodies are skipped.</param>
    /// <param name="audio">Selected metadata without retained payload, or the established empty result.</param>
    /// <param name="error">Container, ambiguity or selected-frame diagnostics in their existing precedence.</param>
    /// <param name="frameOutput">An optional borrowed body destination used only after a complete validation pass.</param>
    /// <param name="outputChannel">The selected original channel allowed to write frame bodies.</param>
    /// <param name="packetObserver">An optional synchronous observer of original private packet facts.</param>
    /// <param name="accessUnitObserver">An optional synchronous observer of complete valid frames.</param>
    /// <param name="inventory">Optional strict declared-versus-observed playback inventory, independent of legacy acceptance.</param>
    /// <param name="cancellationToken">Cancels bounded packet reads and frame processing.</param>
    /// <returns>Whether a video-only source or one complete supported ATRAC stream was admitted.</returns>
    /// <exception cref="IOException">The original cursor or borrowed body destination fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels the walk.</exception>
    private static bool TryRead(
        Stream stream, out PsmfAudioStream audio, out string error, Stream? frameOutput = null,
        byte? outputChannel = null, Action<PsmfAudioPacketTiming>? packetObserver = null,
        Action<PsmfAudioAccessUnit>? accessUnitObserver = null, PsmfPlaybackInventory? inventory = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        audio = PsmfAudioStream.Empty;

        if (!stream.CanRead || !stream.CanSeek)
        {
            error = "PSMF input must be readable and seekable";
            inventory?.MarkUnsupported(error);
            return false;
        }

        if (!TryReadPsmfBounds(stream, out var streamStart, out var streamEnd, out error))
        {
            inventory?.MarkMalformed(error);
            return false;
        }

        inventory?.ReadDirectory(stream, streamStart, cancellationToken);
        stream.Position = streamStart;
        var privateStreams = new Dictionary<byte, PsmfAudioFrameAccumulator>();
        byte[]? packetBuffer = null;
        var privatePacketCounts = new Dictionary<byte, int>();

        try
        {
            while (stream.Position < streamEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourcePesOffset = stream.Position;
                if (!TryReadStartCode(stream, streamEnd, out var streamId))
                {
                    error = "PSMF packet boundary does not contain a start code";
                    inventory?.MarkMalformed(error);
                    return false;
                }

                if (streamId == PackHeaderId)
                {
                    if (!TrySkipPackHeader(stream, streamEnd))
                    {
                        error = "PSMF pack header is truncated";
                        inventory?.MarkMalformed(error);
                        return false;
                    }

                    continue;
                }

                if (streamId == ProgramEndId)
                {
                    continue;
                }

                // Every other top-level PSMF packet used by the corpus has a
                // 16-bit MPEG-PES length. Skipping by that stated length is what
                // prevents H.264 start-code emulation from being mistaken for PES.
                if (streamId is < 0xBB or > 0xEF)
                {
                    error = $"Unsupported PSMF start code 0x{streamId:X2}";
                    inventory?.MarkUnsupported(error);
                    return false;
                }

                if (!TryReadPacketLength(stream, streamEnd, out var packetLength))
                {
                    error = $"PSMF packet 0x{streamId:X2} is truncated";
                    inventory?.MarkMalformed(error);
                    return false;
                }

                if (streamId != PrivateStream1Id)
                {
                    var packetEnd = stream.Position + packetLength;
                    inventory?.ObservePacket(streamId, stream, packetLength, cancellationToken);
                    stream.Position = packetEnd;
                    continue;
                }

                packetBuffer ??= ArrayPool<byte>.Shared.Rent(ushort.MaxValue);
                stream.ReadExactly(packetBuffer.AsSpan(0, packetLength));
                if (!TryGetPrivatePayload(packetBuffer.AsMemory(0, packetLength), out var channel, out var payload, out error))
                {
                    inventory?.MarkMalformed(error);
                    return false;
                }

                inventory?.ObservePrivate(channel, packetBuffer.AsSpan(0, packetLength));

                if (!privateStreams.TryGetValue(channel, out var elementaryStream))
                {
                    elementaryStream = new PsmfAudioFrameAccumulator(channel == outputChannel ? frameOutput : null,
                        accessUnitObserver, channel);
                    privateStreams.Add(channel, elementaryStream);
                    privatePacketCounts.Add(channel, 0);
                }

                packetObserver?.Invoke(ReadPacketTiming(packetBuffer.AsSpan(0, packetLength), channel,
                    sourcePesOffset, elementaryStream.BytesReceived, payload.Length));
                elementaryStream.Append(payload.Span, cancellationToken);
                privatePacketCounts[channel]++;
            }

            cancellationToken.ThrowIfCancellationRequested();
            inventory?.MarkWalkComplete();
            if (privateStreams.Count == 0)
            {
                audio = PsmfAudioStream.Empty;
                error = "";
                return true;
            }

            var atracCandidates = privateStreams
                .Where(static pair => pair.Value.IsAtracCandidate)
                .ToArray();
            if (atracCandidates.Length == 0)
            {
                error = "PSMF private stream does not contain ATRAC3+ frames";
                inventory?.MarkUnsupported(error);
                return false;
            }

            if (atracCandidates.Length != 1)
            {
                error =
                    $"PSMF contains {atracCandidates.Length} ATRAC3+ streams; multiple-track muxing is not supported";
                inventory?.MarkUnsupported(error);
                return false;
            }

            var candidate = atracCandidates[0];
            var complete = candidate.Value.TryComplete(candidate.Key, privatePacketCounts[candidate.Key], out audio, out error);
            if (!complete)
            {
                inventory?.MarkMalformed(error);
            }
            return complete;
        }
        finally
        {
            if (packetBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(packetBuffer);
            }
        }
    }

    /// <summary>Copies fixed-size private header and timestamp facts from a packet whose payload extent was already validated.</summary>
    /// <param name="packet">The borrowed complete PES bytes after the packet-length field.</param>
    /// <param name="channel">The already validated original private channel.</param>
    /// <param name="sourcePesOffset">The original packet start-code offset.</param>
    /// <param name="elementaryOffset">The channel's framed byte count before this payload.</param>
    /// <param name="payloadLength">The validated elementary payload extent.</param>
    /// <returns>Raw packet observations without assigning a timestamp to any access unit.</returns>
    private static PsmfAudioPacketTiming ReadPacketTiming(ReadOnlySpan<byte> packet, byte channel,
        long sourcePesOffset, long elementaryOffset, int payloadLength)
    {
        var privateHeaderOffset = 4 + packet[2];
        var privateHeaderLength = channel is >= 0xB0 and <= 0xBF ? 4 : 3;
        uint privateHeader = 0;
        foreach (var value in packet.Slice(privateHeaderOffset, privateHeaderLength))
        {
            privateHeader = privateHeader << 8 | value;
        }

        var flags = (byte)(packet[1] >> 6);
        long? presentationTimestamp = null;
        long? decodeTimestamp = null;
        var malformed = flags == 1;
        if (flags is 2 or 3)
        {
            if (packet[2] >= 5 && MpegPesTimestamp.TryReadField(packet.Slice(3, 5), flags == 3 ? 3 : 2,
                    out var timestamp))
            {
                presentationTimestamp = timestamp;
            }
            else
            {
                malformed = true;
            }
        }
        if (flags == 3)
        {
            if (packet[2] >= 10 && MpegPesTimestamp.TryReadField(packet.Slice(8, 5), 1, out var timestamp))
            {
                decodeTimestamp = timestamp;
            }
            else
            {
                malformed = true;
            }
        }
        return new PsmfAudioPacketTiming(channel, sourcePesOffset, elementaryOffset, payloadLength,
            privateHeader, privateHeaderLength, flags, presentationTimestamp, decodeTimestamp, malformed);
    }

    private static bool TryReadPsmfBounds(
        Stream stream,
        out long streamStart,
        out long streamEnd,
        out string error)
    {
        streamStart = 0;
        streamEnd = 0;

        if (stream.Length < PsmfHeaderMinimumSize)
        {
            error = "PSMF header is truncated";
            return false;
        }

        Span<byte> header = stackalloc byte[PsmfHeaderMinimumSize];
        stream.Position = 0;
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("PSMF"u8))
        {
            error = "Not a PSMF container";
            return false;
        }

        streamStart = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        var streamSize = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        streamEnd = streamStart + streamSize;
        if (streamStart < PsmfHeaderMinimumSize || streamSize == 0 || streamEnd != stream.Length)
        {
            error = "PSMF header and stream sizes do not consume the file";
            return false;
        }

        error = "";
        return true;
    }

    private static bool TryGetPrivatePayload(
        ReadOnlyMemory<byte> packet,
        out byte channel,
        out ReadOnlyMemory<byte> payload,
        out string error)
    {
        channel = 0;
        payload = default;
        var bytes = packet.Span;
        if (bytes.Length < 7 || (bytes[0] & 0xC0) != 0x80)
        {
            error = "PSMF private packet has an unsupported PES header";
            return false;
        }

        var payloadOffset = 3 + bytes[2];
        if (payloadOffset >= packet.Length)
        {
            error = "PSMF private packet PES header is truncated";
            return false;
        }

        channel = bytes[payloadOffset++];

        // sceMpeg's private-stream grammar: a three-byte PSP sub-header follows
        // the channel; 0xB0-0xBF channels carry one additional byte.
        var privateHeaderSize = channel is >= 0xB0 and <= 0xBF ? 4 : 3;
        if (payloadOffset + privateHeaderSize > packet.Length)
        {
            error = "PSMF private audio sub-header is truncated";
            return false;
        }

        payload = packet[(payloadOffset + privateHeaderSize)..];
        error = "";
        return true;
    }

    private static void WriteOmaHeader(Stream output, ushort codecParameters)
    {
        Span<byte> header = stackalloc byte[OmaHeaderSize];
        header.Clear();
        "EA3\0"u8.CopyTo(header);
        header[5] = OmaHeaderSize;
        header[6] = 0xFF;
        header[7] = 0xFF;
        header[32] = 1; // FFmpeg OMA codec id: ATRAC3+.
        BinaryPrimitives.WriteUInt16BigEndian(header[34..], codecParameters);
        output.Write(header);
    }

    private static bool TryReadStartCode(Stream stream, long end, out byte streamId)
    {
        streamId = 0;
        Span<byte> startCode = stackalloc byte[4];
        if (end - stream.Position < startCode.Length)
        {
            return false;
        }

        stream.ReadExactly(startCode);
        if (((startCode[0] << 16) | (startCode[1] << 8) | startCode[2]) != StartCodePrefix)
        {
            return false;
        }

        streamId = startCode[3];
        return true;
    }

    private static bool TrySkipPackHeader(Stream stream, long end)
    {
        Span<byte> header = stackalloc byte[10];
        if (end - stream.Position < header.Length)
        {
            return false;
        }

        stream.ReadExactly(header);
        var stuffingLength = header[9] & 0x07;
        if (end - stream.Position < stuffingLength)
        {
            return false;
        }

        stream.Position += stuffingLength;
        return true;
    }

    private static bool TryReadPacketLength(Stream stream, long end, out int packetLength)
    {
        packetLength = 0;
        if (end - stream.Position < sizeof(ushort))
        {
            return false;
        }

        Span<byte> length = stackalloc byte[sizeof(ushort)];
        stream.ReadExactly(length);
        packetLength = BinaryPrimitives.ReadUInt16BigEndian(length);
        return packetLength > 0 && end - stream.Position >= packetLength;
    }

    /// <summary>Releases one OMA input only after its upstream process and publication stage have retired.</summary>
    /// <param name="owner">The retryable owner of the exact private OMA file.</param>
    /// <param name="path">The owned path retained for diagnostics when release is deferred or fails.</param>
    /// <param name="failure">The original operation exception, when present.</param>
    /// <param name="result">The completed result, retained when a later input release fails.</param>
    /// <returns>The original failure, or the first independent input-retirement failure.</returns>
    private static Exception? RetireOma(IAsyncDisposable owner, string path, Exception? failure,
        AudioConvertResult? result)
    {
        if (failure is not null && AudioProcessRetirement.RetainPrerequisite(failure, owner))
        {
            failure.Data[PreparedInputPathDataKey] = path;
            return failure;
        }

        try
        {
            owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            failure ??= cleanup;
            if (!ReferenceEquals(failure, cleanup))
            {
                failure.Data[InputCleanupDataKey] = cleanup;
            }
            failure.Data[PreparedInputPathDataKey] = path;
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            if (result is not null)
            {
                failure.Data["PsmfAudioExtractor.OperationResult"] = result;
            }
        }

        return failure;
    }

}
