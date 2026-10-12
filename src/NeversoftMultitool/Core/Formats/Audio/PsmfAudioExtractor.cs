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
    private const int AtracFrameHeaderSize = 8;
    private const int SamplesPerFrame = 2048;
    private const byte PackHeaderId = 0xBA;
    private const byte ProgramEndId = 0xB9;
    private const byte PrivateStream1Id = 0xBD;
    private const int StartCodePrefix = 0x000001;

    // This is the sample-rate table used by FFmpeg's OMA demuxer, in hertz.
    private static readonly int[] SampleRates = [32_000, 44_100, 48_000, 88_200, 96_000];

    // ATRAC-X stores a channel-layout id rather than a literal channel count.
    // These counts mirror FFmpeg's oma_chid_to_native_layout table.
    private static readonly int[] ChannelCounts = [1, 2, 3, 4, 6, 7, 8];

    public static PsmfAudioProbeResult? Probe(string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.OpenRead(inputPath);
            var parsed = TryRead(stream, out var audio, out _, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return parsed ? audio.Metadata : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>In-memory counterpart used for archive-backed PMF entries.</summary>
    public static PsmfAudioProbeResult? Probe(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        var parsed = TryRead(stream, out var audio, out _, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return parsed ? audio.Metadata : null;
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
            TryRead(input, out var audio, out _, cancellationToken) ? audio.Metadata : null, cancellationToken);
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
        var omaPath = Path.Combine(outputDirectory, $".nmt-psmf-{Guid.NewGuid():N}.oma");
        var omaOwner = new TransactionalTemporaryFile(omaPath);
        AudioConvertResult? result = null;
        Exception? failure = null;

        try
        {
            PsmfAudioProbeResult probe;
            string error;
            bool extracted;
            if (inputStream is not null)
            {
                extracted = TryWriteOma(inputStream, omaPath, out probe, out error, cancellationToken);
            }
            else if (inputPath is not null)
            {
                extracted = TryWriteOma(inputPath, omaPath, out probe, out error, cancellationToken);
            }
            else
            {
                extracted = TryWriteOma(inputData!, omaPath, out probe, out error, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!extracted)
            {
                result = new AudioConvertResult { ErrorMessage = error };
            }
            else if (!probe.HasAudio)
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
                    omaPath,
                    outputStem,
                    outputDirectory,
                    probe.SampleRate,
                    probe.Channels,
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

        failure = RetireOma(omaOwner, omaPath, failure, result);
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

    private static bool TryWriteOma(
        Stream stream,
        string outputPath,
        out PsmfAudioProbeResult probe,
        out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = TryRead(stream, out var audio, out error, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!parsed)
            {
                probe = PsmfAudioProbeResult.Empty;
                return false;
            }

            probe = audio.Metadata;
            if (!probe.HasAudio)
            {
                error = "";
                return true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var parent = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            using var output = new FileStream(
                outputPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.SequentialScan);
            WriteOmaHeader(output, audio.CodecParameters);
            for (var offset = 0; offset < audio.FrameBodies.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(64 * 1024, audio.FrameBodies.Length - offset);
                output.Write(audio.FrameBodies.AsSpan(offset, count));
                offset += count;
            }

            cancellationToken.ThrowIfCancellationRequested();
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

    private static bool TryRead(
        Stream stream, out PsmfAudioStream audio, out string error, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        audio = PsmfAudioStream.Empty;

        if (!stream.CanRead || !stream.CanSeek)
        {
            error = "PSMF input must be readable and seekable";
            return false;
        }

        if (!TryReadPsmfBounds(stream, out var streamStart, out var streamEnd, out error))
        {
            return false;
        }

        stream.Position = streamStart;
        var privateStreams = new Dictionary<byte, MemoryStream>();
        var privatePacketCounts = new Dictionary<byte, int>();

        try
        {
            while (stream.Position < streamEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadStartCode(stream, streamEnd, out var streamId))
                {
                    error = "PSMF packet boundary does not contain a start code";
                    return false;
                }

                if (streamId == PackHeaderId)
                {
                    if (!TrySkipPackHeader(stream, streamEnd))
                    {
                        error = "PSMF pack header is truncated";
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
                    return false;
                }

                if (!TryReadPacketLength(stream, streamEnd, out var packetLength))
                {
                    error = $"PSMF packet 0x{streamId:X2} is truncated";
                    return false;
                }

                if (streamId != PrivateStream1Id)
                {
                    stream.Position += packetLength;
                    continue;
                }

                var packet = new byte[packetLength];
                stream.ReadExactly(packet);
                if (!TryGetPrivatePayload(packet, out var channel, out var payload, out error))
                {
                    return false;
                }

                if (!privateStreams.TryGetValue(channel, out var elementaryStream))
                {
                    elementaryStream = new MemoryStream();
                    privateStreams.Add(channel, elementaryStream);
                    privatePacketCounts.Add(channel, 0);
                }

                elementaryStream.Write(payload.Span);
                privatePacketCounts[channel]++;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (privateStreams.Count == 0)
            {
                audio = PsmfAudioStream.Empty;
                error = "";
                return true;
            }

            var atracCandidates = privateStreams
                .Where(static pair => StartsWithAtracSync(pair.Value))
                .ToArray();
            if (atracCandidates.Length == 0)
            {
                error = "PSMF private stream does not contain ATRAC3+ frames";
                return false;
            }

            if (atracCandidates.Length != 1)
            {
                error =
                    $"PSMF contains {atracCandidates.Length} ATRAC3+ streams; multiple-track muxing is not supported";
                return false;
            }

            var candidate = atracCandidates[0];
            if (!TryReadAtracFrames(
                    candidate.Value.ToArray(),
                    candidate.Key,
                    privatePacketCounts[candidate.Key],
                    out audio,
                    out error, cancellationToken))
            {
                return false;
            }

            return true;
        }
        finally
        {
            foreach (var scratch in privateStreams.Values)
            {
                scratch.Dispose();
            }
        }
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
        byte[] packet,
        out byte channel,
        out ReadOnlyMemory<byte> payload,
        out string error)
    {
        channel = 0;
        payload = default;
        if (packet.Length < 7 || (packet[0] & 0xC0) != 0x80)
        {
            error = "PSMF private packet has an unsupported PES header";
            return false;
        }

        var payloadOffset = 3 + packet[2];
        if (payloadOffset >= packet.Length)
        {
            error = "PSMF private packet PES header is truncated";
            return false;
        }

        channel = packet[payloadOffset++];

        // sceMpeg's private-stream grammar: a three-byte PSP sub-header follows
        // the channel; 0xB0-0xBF channels carry one additional byte.
        var privateHeaderSize = channel is >= 0xB0 and <= 0xBF ? 4 : 3;
        if (payloadOffset + privateHeaderSize > packet.Length)
        {
            error = "PSMF private audio sub-header is truncated";
            return false;
        }

        payload = packet.AsMemory(payloadOffset + privateHeaderSize);
        error = "";
        return true;
    }

    private static bool TryReadAtracFrames(
        byte[] elementaryStream,
        byte privateStreamId,
        int packetCount,
        out PsmfAudioStream audio,
        out string error,
        CancellationToken cancellationToken)
    {
        audio = PsmfAudioStream.Empty;
        if (elementaryStream.Length < AtracFrameHeaderSize)
        {
            error = "PSMF ATRAC3+ stream is truncated";
            return false;
        }

        var codecParameters = BinaryPrimitives.ReadUInt16BigEndian(elementaryStream.AsSpan(2));
        var channelId = (codecParameters >> 10) & 0x07;
        var sampleRateIndex = (codecParameters >> 13) & 0x07;
        if (channelId < 1 || channelId > ChannelCounts.Length || sampleRateIndex >= SampleRates.Length)
        {
            error = "PSMF ATRAC3+ frame declares an unsupported channel layout or sample rate";
            return false;
        }

        var frameSize = (codecParameters & 0x03FF) * 8 + 16;
        if (frameSize <= AtracFrameHeaderSize)
        {
            error = "PSMF ATRAC3+ frame size is invalid";
            return false;
        }

        using var frameBodies = new MemoryStream(elementaryStream.Length);
        var frameCount = 0;
        for (var offset = 0; offset < elementaryStream.Length; offset += frameSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset + frameSize > elementaryStream.Length)
            {
                error = "PSMF ATRAC3+ stream ends in a partial frame";
                return false;
            }

            var frame = elementaryStream.AsSpan(offset, frameSize);
            if (frame[0] != 0x0F || frame[1] != 0xD0)
            {
                error = $"PSMF ATRAC3+ sync is missing at frame {frameCount}";
                return false;
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(frame[2..]) != codecParameters)
            {
                error = $"PSMF ATRAC3+ codec parameters change at frame {frameCount}";
                return false;
            }

            frameBodies.Write(frame[AtracFrameHeaderSize..]);
            frameCount++;
        }

        if (frameCount == 0)
        {
            error = "PSMF ATRAC3+ stream contains no complete frames";
            return false;
        }

        var probe = new PsmfAudioProbeResult(
            true,
            privateStreamId,
            packetCount,
            frameCount,
            frameSize,
            SampleRates[sampleRateIndex],
            ChannelCounts[channelId - 1],
            frameCount * SamplesPerFrame / (double)SampleRates[sampleRateIndex]);
        audio = new PsmfAudioStream(probe, codecParameters, frameBodies.ToArray());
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

    private static bool StartsWithAtracSync(MemoryStream stream)
    {
        var buffer = stream.GetBuffer();
        return stream.Length >= 2 && buffer[0] == 0x0F && buffer[1] == 0xD0;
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
    private static Exception? RetireOma(TransactionalTemporaryFile owner, string path, Exception? failure,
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

    private sealed record PsmfAudioStream(
        PsmfAudioProbeResult Metadata,
        ushort CodecParameters,
        byte[] FrameBodies)
    {
        public static PsmfAudioStream Empty { get; } = new(
            PsmfAudioProbeResult.Empty,
            0,
            []);
    }
}
