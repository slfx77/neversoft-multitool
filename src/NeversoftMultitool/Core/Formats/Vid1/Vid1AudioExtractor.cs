using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>
///     Extracts custom Vorbis audio carried inside Factor 5 VID1 movie containers.
/// </summary>
public static class Vid1AudioExtractor
{
    private const int HeadChildOffset = 0x0C;
    private const int FrameHeaderSize = 0x20;
    private const int AuddPacketDataOffset = 0x14;
    private const uint OggCrcPolynomial = 0x04C11DB7;

    public static Vid1AudioProbeResult? Probe(string inputPath, int trackIndex = 0)
    {
        return TryProbe(inputPath, out var probe, out _, trackIndex)
            ? probe
            : null;
    }

    /// <summary>In-memory variant of <see cref="Probe(string, int)" />.</summary>
    public static Vid1AudioProbeResult? Probe(byte[] data, int trackIndex = 0)
    {
        try
        {
            using var input = new MemoryStream(data, writable: false);
            if (!TryScanVid1(input, out var tracks, out _) ||
                trackIndex < 0 || trackIndex >= tracks.Count)
            {
                return null;
            }

            return CreateProbe(tracks[trackIndex], tracks.Count);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Probes every audio track in a VID1 file (e.g. one per dubbed language).</summary>
    public static IReadOnlyList<Vid1AudioProbeResult> ProbeTracks(string inputPath)
    {
        return TryProbeTracks(inputPath, out var probes, out _)
            ? probes
            : [];
    }

    /// <summary>In-memory variant of <see cref="ProbeTracks(string)" />.</summary>
    public static IReadOnlyList<Vid1AudioProbeResult> ProbeTracks(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data, writable: false);
            if (!TryScanVid1(input, out var tracks, out _))
            {
                return [];
            }

            return tracks.Select(track => CreateProbe(track, tracks.Count)).ToArray();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Inspects every original VID1 language through a retained asset cursor without collecting audio payloads.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels source preparation and the existing bounded metadata scan.</param>
    /// <returns>Metadata in original language order, or an empty list for an invalid container.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or inspection is canceled.</exception>
    /// <exception cref="IOException">Source access, temporary storage or owned-cursor retirement fails.</exception>
    /// <remarks>Seekable inputs expose their remaining range; forward-only inputs use the existing bounded snapshot.
    /// The callback retains the byte probe's malformed-metadata fallback, including numeric overflow. Cancellation is
    /// not normalized; the source owner restores observed source failures after the callback and retires owned cursors.
    /// The caller keeps ownership of the asset and its lease through the operation's cursor retirement.</remarks>
    public static IReadOnlyList<Vid1AudioProbeResult> ProbeTracks(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute<IReadOnlyList<Vid1AudioProbeResult>>(source, input =>
        {
            try
            {
                return TryProbeTracks(input, out var probes, out _, cancellationToken) ? probes : [];
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return [];
            }
        }, cancellationToken);
    }

    /// <summary>
    ///     Converts VID1 audio to WAV. If <paramref name="trackIndex" /> is null, every audio
    ///     track is converted (one file per dubbed language track); otherwise only the
    ///     requested track is written. The first track is always named "{stem}.wav" for
    ///     backwards compatibility with single-track files; additional tracks are named
    ///     "{stem}_track{N}.wav".
    /// </summary>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir, int? trackIndex = null)
    {
        return ConvertToWav(inputPath, outputDir, trackIndex, CancellationToken.None);
    }

    /// <summary>Converts the selected original language tracks while retaining one source and canceling bounded work.</summary>
    /// <param name="inputPath">The source held open throughout conversion.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels scans, packet writing and the owned ffmpeg process.</param>
    /// <param name="trackIndex">An original language ordinal, or null for all tracks.</param>
    /// <returns>The existing result; cancellation reports "Cancelled" and retains earlier completed tracks.</returns>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir,
        int? trackIndex, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = File.OpenRead(inputPath);
            return ConvertToWavAsync(
                input,
                Path.GetFileNameWithoutExtension(inputPath),
                outputDir,
                trackIndex, cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AudioConvertResult { ErrorMessage = "Cancelled" };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>In-memory variant of <see cref="ConvertToWav(string, string, int?)" />.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir, int? trackIndex = null)
    {
        using var input = new MemoryStream(data, writable: false);
        return ConvertToWavAsync(input, stem, outputDir, trackIndex, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Uses the same bounded conversion pipeline for already-owned bytes with explicit cancellation.</summary>
    /// <param name="data">Borrowed VID1 bytes, never copied as a complete second input.</param>
    /// <param name="stem">The existing output naming stem.</param>
    /// <param name="outputDir">The destination directory.</param>
    /// <param name="cancellationToken">Cancels scans, packet writing and ffmpeg.</param>
    /// <param name="trackIndex">An original language ordinal, or null for all tracks.</param>
    /// <returns>The original conversion result, with "Cancelled" for supplied-token cancellation.</returns>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir,
        int? trackIndex, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = new MemoryStream(data, writable: false);
            return ConvertToWavAsync(input, stem, outputDir, trackIndex, cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AudioConvertResult { ErrorMessage = "Cancelled" };
        }
    }

    /// <summary>Converts an asset occurrence through an owned cursor without buffering the complete VID1 input.</summary>
    /// <param name="source">The borrowed asset whose archive or source lease remains retained by the caller.</param>
    /// <param name="stem">The planned output stem, independent of the physical or archive member name.</param>
    /// <param name="outputDir">The destination directory using the existing per-track output policy.</param>
    /// <param name="trackIndex">One original language ordinal, or null for all original languages in order.</param>
    /// <param name="cancellationToken">Cancels source preparation and bounded conversion work.</param>
    /// <param name="transcoder">An optional per-track Ogg-to-WAV adapter; null uses the existing FFmpeg decoder.</param>
    /// <returns>The original conversion result after all owned cursors have retired.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening or preparing the original source is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails to read, seek or retire.</exception>
    /// <remarks>
    /// Seekable inputs use their remaining range directly. Forward-only inputs use Shared's bounded, delete-on-close
    /// seekable snapshot. Source failures retain their original identity, even when an existing decoder reports a
    /// failure result. Conversion-phase cancellation keeps the existing "Cancelled" result. Earlier completed track
    /// outputs remain in place. A separate retirement failure accompanying that result is reported through Trace;
    /// otherwise retirement failure is propagated, with secondary cleanup attached to an original exception.
    /// The existing stream decoder discovers FFmpeg before scanning VID1. A seekable source therefore need not be read
    /// when FFmpeg is missing; forward-only snapshot preparation still reads the original source before that check.
    /// </remarks>
    internal static async Task<AudioConvertResult> ConvertToWavAsync(AssetSource source, string stem, string outputDir,
        int? trackIndex, CancellationToken cancellationToken,
        Func<string, string, CancellationToken, Task<(bool Success, string Error)>>? transcoder = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        using var observed = new AudioSourceReadStream(input, allowSeek: true);
        BorrowedReadOnlyRangeStream? range = null;
        SeekableInputSnapshot? snapshot = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            Stream conversionInput;
            if (observed.CanSeek)
            {
                var position = observed.Position;
                var length = observed.Length;
                if (position < 0 || position > length)
                {
                    throw new IOException("The VID1 source position is outside its readable extent.");
                }

                range = new BorrowedReadOnlyRangeStream(observed, position, length - position, cancellationToken);
                conversionInput = range;
            }
            else
            {
                snapshot = SeekableInputSnapshot.Create(observed, long.MaxValue, cancellationToken);
                conversionInput = snapshot.Stream;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                result = await ConvertToWavAsync(conversionInput, stem, outputDir, trackIndex, cancellationToken,
                    transcoder).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = new AudioConvertResult { ErrorMessage = "Cancelled" };
            }

            observed.ThrowIfSourceFailed();
        }
        catch (Exception error)
        {
            failure = RestoreSourceFailure(observed, error);
        }
        finally
        {
            failure = await RetireSourceInputAsync(input, range, snapshot, result, failure, cancellationToken)
                .ConfigureAwait(false);
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result ?? throw new InvalidOperationException("VID1 conversion completed without a result.");
    }

    /// <summary>Restores an observed source error's identity while retaining distinct range-restoration failures.</summary>
    /// <param name="observed">The nonowning observer retaining the first original source exception.</param>
    /// <param name="operationFailure">The thrown operation exception, which may combine reading and cursor restoration.</param>
    /// <returns>The original source exception with independent follow-up diagnostics, or the unchanged operation exception.</returns>
    private static Exception RestoreSourceFailure(AudioSourceReadStream observed, Exception operationFailure)
    {
        Exception sourceFailure;
        try
        {
            observed.ThrowIfSourceFailed();
            return operationFailure;
        }
        catch (Exception error)
        {
            sourceFailure = error;
        }

        if (ReferenceEquals(sourceFailure, operationFailure))
        {
            return sourceFailure;
        }

        const string followupKey = "Vid1AudioExtractor.SourceFollowupFailure";
        var followups = new List<Exception>();
        if (sourceFailure.Data[followupKey] is Exception previous)
        {
            CollectSourceFollowups(previous, sourceFailure, followups);
        }

        CollectSourceFollowups(operationFailure, sourceFailure, followups);
        if (followups.Count > 0)
        {
            sourceFailure.Data[followupKey] = followups.Count == 1 ? followups[0] : new AggregateException(followups);
        }

        return sourceFailure;
    }

    /// <summary>Collects independent exception leaves without retaining an aggregate that references the original error.</summary>
    /// <param name="failure">The operation or existing diagnostic exception being inspected.</param>
    /// <param name="sourceFailure">The original source exception excluded from the diagnostic tree.</param>
    /// <param name="followups">The distinct exception leaves retained for the caller's diagnostic.</param>
    private static void CollectSourceFollowups(Exception failure, Exception sourceFailure, List<Exception> followups)
    {
        if (ReferenceEquals(failure, sourceFailure))
        {
            return;
        }

        if (failure is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                CollectSourceFollowups(inner, sourceFailure, followups);
            }
        }
        else if (!followups.Any(existing => ReferenceEquals(existing, failure)))
        {
            followups.Add(failure);
        }
    }

    /// <summary>Retires each owned input component once, after all track conversion work has completed.</summary>
    /// <param name="input">The original cursor opened by this adapter.</param>
    /// <param name="range">The optional nonowning cursor over the source's remaining extent.</param>
    /// <param name="snapshot">The optional delete-on-close forward-input snapshot.</param>
    /// <param name="result">Any decoder result whose cancellation policy must remain unchanged.</param>
    /// <param name="failure">An original source or conversion exception, if one occurred.</param>
    /// <param name="cancellationToken">Identifies an existing conversion-phase cancellation result.</param>
    /// <returns>The original exception or a first retirement failure; secondary failures never replace it.</returns>
    private static async Task<Exception?> RetireSourceInputAsync(Stream input, BorrowedReadOnlyRangeStream? range,
        SeekableInputSnapshot? snapshot, AudioConvertResult? result, Exception? failure,
        CancellationToken cancellationToken)
    {
        try
        {
            if (range is not null)
            {
                await range.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            failure = RecordInputRetirementFailure(failure, error, result, cancellationToken);
        }

        try
        {
            snapshot?.Dispose();
        }
        catch (Exception error)
        {
            failure = RecordInputRetirementFailure(failure, error, result, cancellationToken);
        }

        try
        {
            await input.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = RecordInputRetirementFailure(failure, error, result, cancellationToken);
        }

        return failure;
    }

    /// <summary>Retains an original exception and reports independent cleanup at the legacy result-only cancel boundary.</summary>
    /// <param name="failure">The primary failure whose identity must be preserved.</param>
    /// <param name="cleanupFailure">The independent failure from one attempted retirement.</param>
    /// <param name="result">The existing decoder result, when no primary exception occurred.</param>
    /// <param name="cancellationToken">The exact conversion token used to identify cancellation.</param>
    /// <returns>The original failure, a first cleanup failure, or null when cancellation remains an exact result.</returns>
    private static Exception? RecordInputRetirementFailure(Exception? failure, Exception cleanupFailure,
        AudioConvertResult? result, CancellationToken cancellationToken)
    {
        const string cleanupKey = "Vid1AudioExtractor.InputCleanupFailure";
        if (failure is not null)
        {
            failure.Data[cleanupKey] = failure.Data[cleanupKey] is Exception previous
                ? new AggregateException(previous, cleanupFailure)
                : cleanupFailure;
            return failure;
        }

        if (cancellationToken.IsCancellationRequested && result?.ErrorMessage == "Cancelled")
        {
            Trace.TraceError("VID1 input retirement failed after conversion cancellation: {0}", cleanupFailure);
            return null;
        }

        return cleanupFailure;
    }

    /// <summary>Scans one retained source and writes each requested language without retaining its compressed payloads.</summary>
    /// <param name="input">Borrowed readable seekable source, retained until all selected tracks finish.</param>
    /// <param name="stem">The existing output naming stem.</param>
    /// <param name="outputDir">The destination directory.</param>
    /// <param name="trackIndex">One original track, or null for every original track in order.</param>
    /// <param name="cancellationToken">Cancels packet scans, writes and the owned encoder.</param>
    /// <param name="transcoder">An optional per-track decoder; null preserves the existing FFmpeg route.</param>
    /// <returns>The existing conversion count or failure; earlier completed tracks remain on disk.</returns>
    private static async Task<AudioConvertResult> ConvertToWavAsync(Stream input, string stem, string outputDir,
        int? trackIndex, CancellationToken cancellationToken,
        Func<string, string, CancellationToken, Task<(bool Success, string Error)>>? transcoder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = transcoder is null ? SfdConverter.FindFfmpeg(cancellationToken) : string.Empty;
        if (ffmpeg == null)
        {
            return new AudioConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
        }

        if (!TryScanVid1(input, out var tracks, out var error, cancellationToken: cancellationToken))
        {
            return new AudioConvertResult { ErrorMessage = error };
        }

        if (trackIndex is { } requestedTrack)
        {
            if (requestedTrack < 0 || requestedTrack >= tracks.Count)
            {
                return new AudioConvertResult { ErrorMessage = $"VID1 track {requestedTrack} does not exist" };
            }

            var decoded = await ConvertTrackToWavAsync(input, tracks[requestedTrack],
                TrackOutputPath(outputDir, stem, requestedTrack), ffmpeg, transcoder, cancellationToken)
                .ConfigureAwait(false);
            return decoded.Success
                ? new AudioConvertResult { Success = true, SamplesWritten = 1 }
                : new AudioConvertResult { ErrorMessage = decoded.Error };
        }

        Directory.CreateDirectory(outputDir);
        var written = 0;
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decoded = await ConvertTrackToWavAsync(input, track, TrackOutputPath(outputDir, stem, track.TrackIndex),
                ffmpeg, transcoder, cancellationToken).ConfigureAwait(false);
            if (!decoded.Success)
            {
                return new AudioConvertResult { ErrorMessage = decoded.Error };
            }

            written++;
        }

        return new AudioConvertResult { Success = true, SamplesWritten = written };
    }

    /// <summary>
    ///     The WAV file name <see cref="ConvertToWav(string, string, int?)" /> writes for a given
    ///     track: "{stem}.wav" for the first track, "{stem}_track{N}.wav" for the rest.
    /// </summary>
    public static string GetTrackFileName(string stem, int trackIndex)
    {
        return trackIndex == 0 ? $"{stem}.wav" : $"{stem}_track{trackIndex}.wav";
    }

    private static string TrackOutputPath(string outputDir, string stem, int trackIndex)
    {
        return Path.Combine(outputDir, GetTrackFileName(stem, trackIndex));
    }

    /// <summary>Remuxes one original track into bounded Ogg pages and awaits its existing WAV decoder.</summary>
    /// <param name="input">The borrowed seekable VID1 cursor, retained until decoder completion.</param>
    /// <param name="track">Metadata and packet count from the original complete scan.</param>
    /// <param name="outputPath">The existing final WAV destination for this original language.</param>
    /// <param name="ffmpeg">The resolved decoder path, ignored when an explicit adapter is supplied.</param>
    /// <param name="transcoder">The optional per-track decoder, awaited before scratch and input retirement.</param>
    /// <param name="cancellationToken">Cancels packet reads and decoder execution.</param>
    /// <returns>The existing success or diagnostic, with failed decoder outputs removed under the original policy.</returns>
    private static async Task<(bool Success, string Error)> ConvertTrackToWavAsync(Stream input, Vid1AudioTrack track,
        string outputPath, string ffmpeg,
        Func<string, string, CancellationToken, Task<(bool Success, string Error)>>? transcoder,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        var tempOggPath = Path.Combine(
            Path.GetTempPath(),
            "NeversoftMultitool",
            "Vid1Audio",
            $"{Guid.NewGuid():N}_{Path.GetFileNameWithoutExtension(outputPath)}.ogg");

        try
        {
            var tempDir = Path.GetDirectoryName(tempOggPath);
            if (!string.IsNullOrWhiteSpace(tempDir))
            {
                Directory.CreateDirectory(tempDir);
            }

            if (!TryWriteOggStream(input, track, tempOggPath, out var error, cancellationToken))
            {
                return (false, error);
            }

            cancellationToken.ThrowIfCancellationRequested();
            (bool Success, string Error) decoded;
            try
            {
                decoded = transcoder is null
                    ? await TryDecodeOggToWavAsync(ffmpeg, tempOggPath, outputPath, cancellationToken).ConfigureAwait(false)
                    : await transcoder(tempOggPath, outputPath, cancellationToken).ConfigureAwait(false);
                if (transcoder is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                decoded = (false, "Cancelled");
            }

            if (!decoded.Success)
            {
                TryDeleteFile(outputPath);
                return decoded;
            }

            return (true, string.Empty);
        }
        finally
        {
            TryDeleteFile(tempOggPath);
        }
    }

    internal static bool TryDecodeToPcm16(string inputPath, out Vid1PcmAudio? audio, out string error,
        int trackIndex = 0)
    {
        audio = null;

        var ffmpeg = SfdConverter.FindFfmpeg();
        if (ffmpeg == null)
        {
            error = "ffmpeg not found on PATH";
            return false;
        }

        if (!TryReadTrack(inputPath, trackIndex, out var track, out error))
        {
            return false;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Vid1Audio");
        var tempStem = $"{Guid.NewGuid():N}_{Path.GetFileNameWithoutExtension(inputPath)}";
        var tempOggPath = Path.Combine(tempRoot, tempStem + ".ogg");
        var tempPcmPath = Path.Combine(tempRoot, tempStem + ".s16le");

        try
        {
            Directory.CreateDirectory(tempRoot);

            if (!TryWriteOggStream(track, tempOggPath, out error))
            {
                return false;
            }

            if (!TryDecodeOggToPcm16(ffmpeg, tempOggPath, tempPcmPath, out error))
            {
                return false;
            }

            var pcm = File.ReadAllBytes(tempPcmPath);
            audio = new Vid1PcmAudio(pcm, track.SampleRate, track.Channels, track.TotalSamples);
            error = "";
            return true;
        }
        finally
        {
            TryDeleteFile(tempOggPath);
            TryDeleteFile(tempPcmPath);
        }
    }

    internal static bool TryProbe(string inputPath, out Vid1AudioProbeResult? probe, out string error,
        int trackIndex = 0)
    {
        probe = null;
        if (!TryProbeTracks(inputPath, out var probes, out error))
        {
            return false;
        }

        if (trackIndex < 0 || trackIndex >= probes.Count)
        {
            error = $"VID1 track {trackIndex} does not exist";
            return false;
        }

        probe = probes[trackIndex];
        error = "";
        return true;
    }

    internal static bool TryProbeTracks(string inputPath, out IReadOnlyList<Vid1AudioProbeResult> probes,
        out string error)
    {
        probes = [];

        try
        {
            using var input = File.OpenRead(inputPath);
            return TryProbeTracks(input, out probes, out error);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Validates all language packet boundaries without reading or retaining their audio payloads.</summary>
    /// <param name="input">Borrowed readable seekable VID1 source.</param>
    /// <param name="probes">Metadata in original AUDH order, or an empty result on malformed input.</param>
    /// <param name="error">The existing parser diagnostic on failure.</param>
    /// <param name="cancellationToken">Cancels header and packet-boundary scanning without retaining payloads.</param>
    /// <returns>Whether every declared track has valid packet framing and at least one audio packet.</returns>
    internal static bool TryProbeTracks(Stream input, out IReadOnlyList<Vid1AudioProbeResult> probes,
        out string error, CancellationToken cancellationToken = default)
    {
        probes = [];
        if (!TryScanVid1(input, out var tracks, out error, cancellationToken: cancellationToken))
        {
            return false;
        }

        probes = tracks.Select(track => CreateProbe(track, tracks.Count)).ToArray();
        error = "";
        return true;
    }

    /// <summary>Validates every language and retains only its headers and exact packet count for later streaming.</summary>
    /// <param name="input">Borrowed readable seekable source, protected against changes through playback and replay.</param>
    /// <param name="tracks">Original AUDH order with empty audio-payload lists, or an empty result on malformed input.</param>
    /// <param name="error">The existing container diagnostic on failure.</param>
    /// <param name="cancellationToken">Cancels bounded header and packet-boundary scanning.</param>
    /// <returns>Whether every original track has valid framing and at least one packet.</returns>
    /// <remarks>The returned headers borrow their association with this exact immutable source. Keep both alive
    /// until all Ogg producers retire; this method neither acquires ownership nor buffers compressed audio.</remarks>
    internal static bool TryReadTrackMetadata(Stream input, out IReadOnlyList<Vid1AudioTrack> tracks,
        out string error, CancellationToken cancellationToken = default)
    {
        tracks = [];
        if (!TryScanVid1(input, out var parsed, out error, cancellationToken: cancellationToken))
        {
            return false;
        }

        tracks = parsed.AsReadOnly();
        return true;
    }

    private static Vid1AudioProbeResult CreateProbe(Vid1AudioTrack track, int trackCount)
    {
        return new Vid1AudioProbeResult(
            "VID1 Vorbis",
            track.SampleRate,
            track.Channels,
            track.TotalSamples,
            track.TrackIndex,
            trackCount);
    }

    internal static bool TryReadPacketHeader(
        ReadOnlySpan<byte> data,
        int offset,
        int endOffset,
        out int packetDataOffset,
        out int packetSize)
    {
        packetDataOffset = 0;
        packetSize = 0;

        if (offset < 0 || offset >= endOffset || endOffset > data.Length)
        {
            return false;
        }

        if (!TryReadPacketPrefix(data.Slice(offset, Math.Min(3, endOffset - offset)), out var headerBytes,
                out packetSize))
        {
            return false;
        }

        packetDataOffset = offset + headerBytes;
        return packetSize <= endOffset - packetDataOffset;
    }

    /// <summary>Decodes the at-most-three-byte packet length prefix without reading packet payload.</summary>
    /// <param name="prefix">Available bytes at the packet header.</param>
    /// <param name="headerBytes">The byte-aligned payload displacement.</param>
    /// <param name="packetSize">The original unsigned packet byte count.</param>
    /// <returns>Whether the complete length field is present.</returns>
    private static bool TryReadPacketPrefix(ReadOnlySpan<byte> prefix, out int headerBytes, out int packetSize)
    {
        headerBytes = 0;
        packetSize = 0;
        var bitOffset = 0;
        var bitEnd = prefix.Length * 8;

        if (!TryReadBitsLsb(prefix, ref bitOffset, bitEnd, 4, out var sizeBits))
        {
            return false;
        }

        if (!TryReadBitsLsb(prefix, ref bitOffset, bitEnd, sizeBits + 1, out packetSize))
        {
            return false;
        }

        if (sizeBits == 0 && packetSize == 0 && prefix[0] == 0x80)
        {
            packetSize = 1;
        }

        headerBytes = AlignToNextByte(bitOffset) / 8;
        return true;
    }

    /// <summary>Reads a single audio track, also reporting the total track count found in the file.</summary>
    private static bool TryReadTrack(
        string inputPath,
        int trackIndex,
        out Vid1AudioTrack track,
        out string error,
        out int trackCount)
    {
        track = null!;
        trackCount = 0;

        if (!TryReadTracks(inputPath, out var tracks, out error))
        {
            return false;
        }

        trackCount = tracks.Count;
        if (trackIndex < 0 || trackIndex >= tracks.Count)
        {
            error = $"VID1 track {trackIndex} does not exist";
            return false;
        }

        track = tracks[trackIndex];
        return true;
    }

    private static bool TryReadTrack(string inputPath, int trackIndex, out Vid1AudioTrack track, out string error)
    {
        return TryReadTrack(inputPath, trackIndex, out track, out error, out _);
    }

    internal static bool TryReadTracks(string inputPath, out IReadOnlyList<Vid1AudioTrack> tracks, out string error)
    {
        tracks = [];

        try
        {
            using var input = File.OpenRead(inputPath);
            if (!TryParseVid1(input, out var parsedTracks, out error))
            {
                return false;
            }

            tracks = parsedTracks;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    ///     Parses every audio track carried in the VID1 file. The HEAD chunk holds one AUDH
    ///     header per track (e.g. one per dubbed language), and each FRAM chunk carries one
    ///     AUDD packet block per track in the same order.
    /// </summary>
    internal static bool TryParseVid1(byte[] data, out List<Vid1AudioTrack> tracks, out string error)
    {
        using var input = new MemoryStream(data, writable: false);
        return TryParseVid1(input, out tracks, out error);
    }

    /// <summary>Materializes packets only for compatibility callers that explicitly request the existing packet lists.</summary>
    /// <param name="input">Borrowed readable seekable source.</param>
    /// <param name="tracks">The original track metadata and owned packet arrays.</param>
    /// <param name="error">The existing parser diagnostic on failure.</param>
    /// <returns>Whether the complete container is valid.</returns>
    private static bool TryParseVid1(Stream input, out List<Vid1AudioTrack> tracks, out string error)
    {
        var packets = new List<List<byte[]>>();
        if (!TryScanVid1(input, out tracks, out error, (track, offset, size) =>
            {
                while (packets.Count <= track)
                {
                    packets.Add([]);
                }

                packets[track].Add(ReadPacket(input, offset, size));
            }))
        {
            return false;
        }

        tracks = tracks.Select(track => track with { AudioPackets = packets[track.TrackIndex] }).ToList();
        return true;
    }

    /// <summary>Scans bounded chunk and packet headers while optionally consuming one audio packet at a time.</summary>
    /// <param name="input">Borrowed readable seekable source; offsets are relative to its beginning.</param>
    /// <param name="tracks">Metadata, setup packets and counts without retained audio payloads.</param>
    /// <param name="error">The existing parser diagnostic on failure.</param>
    /// <param name="consumePacket">Optional synchronous consumer of an original track index and exact payload range.</param>
    /// <param name="cancellationToken">Cancels between bounded chunk, header and packet reads.</param>
    /// <returns>Whether every original track has complete packet framing and at least one packet.</returns>
    private static bool TryScanVid1(Stream input, out List<Vid1AudioTrack> tracks, out string error,
        Action<int, long, int>? consumePacket = null, CancellationToken cancellationToken = default)
    {
        tracks = [];
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryReadChunk(input, 0, input.Length, out var rootChunk, out error))
        {
            return false;
        }

        if (rootChunk.Tag != "VID1")
        {
            error = "Not a VID1 file";
            return false;
        }

        if (!TryReadChunk(input, rootChunk.EndOffset, input.Length, out var headChunk, out error))
        {
            return false;
        }

        if (headChunk.Tag != "HEAD")
        {
            error = "VID1 HEAD chunk not found";
            return false;
        }

        if (!TryCollectAudioHeaderChunks(input, headChunk.Offset + HeadChildOffset, headChunk.EndOffset,
                out var audhChunks, out error, cancellationToken))
        {
            return false;
        }

        var trackHeaders = new List<Vid1AudioTrack>(audhChunks.Count);
        foreach (var audhChunk in audhChunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseAudioHeader(input, audhChunk, out var sampleRate, out var channels, out var totalSamples,
                    out var idPacket, out var setupPacket, out error))
            {
                return false;
            }

            trackHeaders.Add(new Vid1AudioTrack(
                trackHeaders.Count, sampleRate, channels, totalSamples, idPacket, setupPacket, []));
        }

        var packetCounts = new int[trackHeaders.Count];
        var scanOffset = headChunk.EndOffset;

        while (input.Length - scanOffset >= 8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadChunk(input, scanOffset, input.Length, out var chunk, out error))
            {
                if (IsZeroPaddingRange(input, scanOffset, input.Length, cancellationToken))
                {
                    break;
                }

                return false;
            }

            if (chunk.Tag == "FRAM" && !TryCollectFrameAudioPackets(input, chunk, packetCounts, consumePacket, out error,
                    cancellationToken))
            {
                return false;
            }

            scanOffset = chunk.EndOffset;
        }

        for (var i = 0; i < trackHeaders.Count; i++)
        {
            if (packetCounts[i] == 0)
            {
                error = trackHeaders.Count > 1
                    ? $"VID1 audio packets were not found for track {i}"
                    : "VID1 audio packets were not found";
                return false;
            }
        }

        tracks = trackHeaders
            .Select(header => header with { AudioPacketCount = packetCounts[header.TrackIndex] })
            .ToList();
        error = "";
        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }

    /// <summary>
    ///     Collects the sequential run of AUDH chunks in HEAD, starting from the first one found
    ///     (skipping VIDH and any other leading children) and stopping at the first non-AUDH
    ///     chunk, read failure, or trailing zero padding.
    /// </summary>
    private static bool TryCollectAudioHeaderChunks(
        Stream input,
        long startOffset,
        long endOffset,
        out List<Vid1Chunk> chunks,
        out string error, CancellationToken cancellationToken)
    {
        chunks = [];

        if (!TryFindChunk(input, startOffset, endOffset, "AUDH", out var first, out error, cancellationToken))
        {
            return false;
        }

        chunks.Add(first);
        var offset = first.EndOffset;

        while (offset + 8 <= endOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsZeroPaddingRange(input, offset, endOffset, cancellationToken))
            {
                break;
            }

            if (!TryReadChunk(input, offset, endOffset, out var candidate, out _))
            {
                break;
            }

            if (candidate.Tag != "AUDH")
            {
                break;
            }

            chunks.Add(candidate);
            offset = candidate.EndOffset;
        }

        error = "";
        return true;
    }

    private static bool TryCollectFrameAudioPackets(
        Stream input,
        Vid1Chunk frameChunk,
        int[] packetCounts,
        Action<int, long, int>? consumePacket,
        out string error, CancellationToken cancellationToken)
    {
        error = "";
        var childOffset = FindFrameChildOffset(input, frameChunk);
        if (childOffset < 0)
        {
            return true;
        }

        // Each frame carries one AUDD block per audio track, in the same order as the
        // AUDH headers in HEAD (e.g. English, French, Italian, German, Spanish).
        var audioChunkIndex = 0;
        while (childOffset + 8 <= frameChunk.EndOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadChunk(input, childOffset, frameChunk.EndOffset, out var chunk, out error))
            {
                return false;
            }

            if (chunk.Tag == "AUDD")
            {
                var trackIndex = Math.Min(audioChunkIndex, packetCounts.Length - 1);
                if (!TryCollectAudioBlockPackets(input, chunk, trackIndex, packetCounts, consumePacket, out error,
                        cancellationToken))
                {
                    return false;
                }

                audioChunkIndex++;
            }

            childOffset = chunk.EndOffset;
        }

        error = "";
        return true;
    }

    private static long FindFrameChildOffset(Stream input, Vid1Chunk frameChunk)
    {
        var preferred = frameChunk.Offset + FrameHeaderSize;
        if (preferred + 8 <= frameChunk.EndOffset &&
            TryReadChunk(input, preferred, frameChunk.EndOffset, out var firstChild, out _) &&
            IsFramePayloadTag(firstChild.Tag))
        {
            return preferred;
        }

        var searchEnd = Math.Min(frameChunk.EndOffset - 8, frameChunk.Offset + 0x40);
        for (var offset = frameChunk.Offset + HeadChildOffset; offset <= searchEnd; offset++)
        {
            if (!LooksLikeFramePayloadTag(input, offset))
            {
                continue;
            }

            if (TryReadChunk(input, offset, frameChunk.EndOffset, out var childChunk, out _) &&
                IsFramePayloadTag(childChunk.Tag))
            {
                return offset;
            }
        }

        return -1;
    }

    private static bool TryCollectAudioBlockPackets(
        Stream input,
        Vid1Chunk auddChunk,
        int trackIndex,
        int[] packetCounts,
        Action<int, long, int>? consumePacket,
        out string error, CancellationToken cancellationToken)
    {
        error = "";

        if (auddChunk.Size < AuddPacketDataOffset)
        {
            error = "AUDD chunk is truncated";
            return false;
        }

        if (auddChunk.Offset + 0x10 > auddChunk.EndOffset)
        {
            error = "AUDD chunk header is truncated";
            return false;
        }

        var packetDataStart = auddChunk.Offset + AuddPacketDataOffset;
        var declaredPacketBytes = checked((int)ReadUInt32BigEndian(input, auddChunk.Offset + 0x0C)) - 6;
        if (declaredPacketBytes <= 0)
        {
            return true;
        }

        var packetDataEnd = Math.Min(auddChunk.EndOffset, packetDataStart + declaredPacketBytes);
        var currentOffset = packetDataStart;

        while (currentOffset < packetDataEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadPacketHeader(input, currentOffset, packetDataEnd, out var packetOffset, out var packetSize))
            {
                error = "VID1 audio packet header is invalid";
                return false;
            }

            if (packetSize > 0)
            {
                packetCounts[trackIndex] = checked(packetCounts[trackIndex] + 1);
                consumePacket?.Invoke(trackIndex, packetOffset, packetSize);
            }

            currentOffset = packetOffset + packetSize;
        }

        return true;
    }

    private static bool TryParseAudioHeader(
        Stream input,
        Vid1Chunk audhChunk,
        out int sampleRate,
        out int channels,
        out int totalSamples,
        out byte[] idPacket,
        out byte[] setupPacket,
        out string error)
    {
        sampleRate = 0;
        channels = 0;
        totalSamples = 0;
        idPacket = [];
        setupPacket = [];

        var metadataOffset = audhChunk.Offset + HeadChildOffset;
        if (metadataOffset + 0x24 >= audhChunk.EndOffset)
        {
            error = "AUDH chunk is truncated";
            return false;
        }

        Span<byte> metadata = stackalloc byte[0x24];
        ReadAt(input, metadataOffset, metadata);
        if (!metadata[..4].SequenceEqual("VAUD"u8))
        {
            error = "VID1 audio codec is not VAUD";
            return false;
        }

        sampleRate = checked((int)BinaryPrimitives.ReadUInt32BigEndian(metadata[4..]));
        channels = metadata[8];
        totalSamples = checked((int)BinaryPrimitives.ReadUInt32BigEndian(metadata[0x20..]));

        if (sampleRate <= 0 || sampleRate > 192000)
        {
            error = $"Invalid VID1 sample rate {sampleRate}";
            return false;
        }

        if (channels <= 0 || channels > 8)
        {
            error = $"Invalid VID1 channel count {channels}";
            return false;
        }

        var headerPacketOffset = metadataOffset + 0x24;
        if (!TryReadPacketHeader(input, headerPacketOffset, audhChunk.EndOffset, out var firstPacketOffset,
                out var firstPacketSize))
        {
            error = "VID1 Vorbis identification header is invalid";
            return false;
        }

        idPacket = ReadPacket(input, firstPacketOffset, firstPacketSize);
        var secondPacketHeaderOffset = firstPacketOffset + firstPacketSize;

        if (!TryReadPacketHeader(input, secondPacketHeaderOffset, audhChunk.EndOffset, out var secondPacketOffset,
                out var secondPacketSize))
        {
            error = "VID1 Vorbis setup header is invalid";
            return false;
        }

        setupPacket = ReadPacket(input, secondPacketOffset, secondPacketSize);

        if (!LooksLikeVorbisPacket(idPacket, 0x01) || !LooksLikeVorbisPacket(setupPacket, 0x05))
        {
            error = "VID1 Vorbis headers are malformed";
            return false;
        }

        error = "";
        return true;
    }

    private static bool TryFindChunk(
        Stream input,
        long startOffset,
        long endOffset,
        string tag,
        out Vid1Chunk chunk,
        out string error, CancellationToken cancellationToken)
    {
        chunk = default;
        error = "";
        var currentOffset = startOffset;

        while (currentOffset + 8 <= endOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadChunk(input, currentOffset, endOffset, out var candidate, out error))
            {
                return false;
            }

            if (candidate.Tag == tag)
            {
                chunk = candidate;
                error = "";
                return true;
            }

            currentOffset = candidate.EndOffset;
        }

        error = $"VID1 chunk {tag} not found";
        return false;
    }

    private static bool TryReadChunk(
        Stream input,
        long offset,
        long limit,
        out Vid1Chunk chunk,
        out string error)
    {
        chunk = default;

        if (offset < 0 || offset > limit || limit - offset < 8 || offset > input.Length - 8)
        {
            error = "VID1 chunk header is truncated";
            return false;
        }

        Span<byte> header = stackalloc byte[8];
        ReadAt(input, offset, header);
        var rawSize = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (rawSize > int.MaxValue)
        {
            error = "VID1 chunk size is invalid";
            return false;
        }

        var size = (int)rawSize;
        if (size < 8)
        {
            error = "VID1 chunk size is invalid";
            return false;
        }

        if (size > limit - offset || size > input.Length - offset)
        {
            error = "VID1 chunk extends beyond the file";
            return false;
        }

        var endOffset = offset + size;
        chunk = new Vid1Chunk(
            Encoding.ASCII.GetString(header[..4]),
            offset,
            size,
            endOffset);
        error = "";
        return true;
    }

    private static bool TryWriteOggStream(Vid1AudioTrack track, string outputPath, out string error)
    {
        error = "";

        try
        {
            using var output = File.Create(outputPath);
            WriteOggHeaders(output, track);
            for (var i = 0; i < track.AudioPackets.Count; i++)
            {
                WriteOggAudioPacket(output, track, track.AudioPackets[i], i, track.AudioPackets.Count);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Writes one track's scratch Ogg using bounded packet reads from the retained conversion source.</summary>
    /// <param name="input">Borrowed readable seekable source.</param>
    /// <param name="track">Metadata and packet count from a completed validation scan.</param>
    /// <param name="outputPath">The exclusively owned scratch file.</param>
    /// <param name="error">The original parser or writer failure.</param>
    /// <param name="cancellationToken">Cancels before each packet or container scan step.</param>
    /// <returns>Whether every selected packet was written.</returns>
    private static bool TryWriteOggStream(Stream input, Vid1AudioTrack track, string outputPath, out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var output = File.Create(outputPath);
            return TryWriteOggTrack(input, track, output, out error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = "Cancelled";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Rebuilds one original language as Ogg without retaining other audio packets or disposing borrowed streams.</summary>
    /// <param name="input">The retained readable seekable VID1 source.</param>
    /// <param name="trackIndex">The original AUDH ordinal, including extra AUDD blocks mapped to the last track.</param>
    /// <param name="output">Borrowed destination receiving complete pages before the next payload is read.</param>
    /// <param name="error">The existing parser or writer error on failure.</param>
    /// <param name="cancellationToken">Cancels bounded scans and stops before reading each next packet.</param>
    /// <returns>Whether the selected language was written completely.</returns>
    internal static bool TryWriteOggStream(Stream input, int trackIndex, Stream output, out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!TryScanVid1(input, out var tracks, out error, cancellationToken: cancellationToken))
            {
                return false;
            }

            if (trackIndex < 0 || trackIndex >= tracks.Count)
            {
                error = $"VID1 track {trackIndex} does not exist";
                return false;
            }

            return TryWriteOggTrack(input, tracks[trackIndex], output, out error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = "Cancelled";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Publishes validated Ogg headers immediately, then streams the selected language's original packets.</summary>
    /// <param name="input">The same protected seekable source used for the completed metadata scan.</param>
    /// <param name="track">Headers and packet count returned by TryReadTrackMetadata, retained unchanged for replay.</param>
    /// <param name="output">Borrowed destination; each complete page is written before the next payload is read.</param>
    /// <param name="error">The existing parser or writer diagnostic on failure.</param>
    /// <param name="cancellationToken">Cancels before output and between bounded packet reads.</param>
    /// <returns>Whether the original track was completely written without repeating its metadata-only scan.</returns>
    /// <remarks>The caller retains source ownership through producer completion. The packet pass still validates
    /// every language's framing; initial admission must have validated the complete source before calling this overload.</remarks>
    internal static bool TryWriteOggStream(Stream input, Vid1AudioTrack track, Stream output, out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(track);
            return TryWriteOggTrack(input, track, output, out error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = "Cancelled";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Writes a previously validated track, rereading only the selected language's bounded audio payloads.</summary>
    /// <param name="input">The retained readable seekable source.</param>
    /// <param name="track">Metadata and count from the initial complete validation scan.</param>
    /// <param name="output">The borrowed Ogg destination.</param>
    /// <param name="error">The existing parser diagnostic on failure.</param>
    /// <param name="cancellationToken">Cancels before each packet read and final success publication.</param>
    /// <returns>Whether the original track was written completely.</returns>
    private static bool TryWriteOggTrack(Stream input, Vid1AudioTrack track, Stream output, out string error,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WriteOggHeaders(output, track);
        var packetIndex = 0;
        if (!TryScanVid1(input, out _, out error, (index, offset, size) =>
            {
                if (index == track.TrackIndex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var packet = ReadPacket(input, offset, size);
                    WriteOggAudioPacket(output, track, packet, packetIndex++, track.AudioPacketCount);
                }
            }, cancellationToken))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }

    /// <summary>Writes the original identification/setup packets and the existing synthetic comment page.</summary>
    /// <param name="output">Borrowed page destination.</param>
    /// <param name="track">The exact selected track.</param>
    private static void WriteOggHeaders(Stream output, Vid1AudioTrack track)
    {
        var serial = 0x31564944u + (uint)track.TrackIndex;
        WriteOggPage(output, track.IdPacket, 0x02, 0, serial, 0);
        WriteOggPage(output, BuildCommentPacket("NeversoftMultitool"), 0, 0, serial, 1);
        WriteOggPage(output, track.SetupPacket, 0, 0, serial, 2);
    }

    /// <summary>Preserves existing sequence, EOS and estimated-granule policy for one audio page.</summary>
    /// <param name="output">Borrowed page destination.</param>
    /// <param name="track">Original track metadata.</param>
    /// <param name="packet">The sole currently retained audio payload.</param>
    /// <param name="packetIndex">The zero-based audio packet ordinal.</param>
    /// <param name="packetCount">The exact count from the completed metadata scan.</param>
    private static void WriteOggAudioPacket(Stream output, Vid1AudioTrack track, byte[] packet,
        int packetIndex, int packetCount)
    {
        var last = packetIndex == packetCount - 1;
        ulong granule = (ulong)(packetIndex + 1);
        if (track.TotalSamples > 0)
        {
            granule = last
                ? (ulong)track.TotalSamples
                : (ulong)Math.Max(1, (int)Math.Round((double)track.TotalSamples * (packetIndex + 1) / packetCount));
        }

        WriteOggPage(output, packet, last ? (byte)0x04 : (byte)0, granule,
            0x31564944u + (uint)track.TrackIndex, (uint)packetIndex + 3);
    }

    private static void WriteOggPage(
        Stream output,
        byte[] packet,
        byte headerType,
        ulong granulePosition,
        uint serialNumber,
        uint sequenceNumber)
    {
        if (packet.Length > 255 * 255)
        {
            throw new InvalidDataException("VID1 Vorbis packet is too large for the Ogg page writer");
        }

        var lacingValues = BuildLacingValues(packet.Length);
        var header = new byte[27 + lacingValues.Length];

        "OggS"u8.CopyTo(header.AsSpan(0, 4));
        header[4] = 0;
        header[5] = headerType;
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(6, 8), granulePosition);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14, 4), serialNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18, 4), sequenceNumber);
        header[26] = checked((byte)lacingValues.Length);
        lacingValues.CopyTo(header.AsSpan(27));

        var crc = ComputeOggCrc(header, packet);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(22, 4), crc);

        output.Write(header);
        output.Write(packet);
    }

    private static byte[] BuildLacingValues(int packetLength)
    {
        var fullSegments = packetLength / 255;
        var remainder = packetLength % 255;
        var segmentCount = fullSegments + 1;
        var lacingValues = new byte[segmentCount];

        for (var i = 0; i < fullSegments; i++)
        {
            lacingValues[i] = 255;
        }

        lacingValues[^1] = checked((byte)remainder);
        return lacingValues;
    }

    private static uint ComputeOggCrc(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
    {
        var crc = 0u;
        crc = UpdateOggCrc(crc, header[..22]);
        crc = UpdateOggCrc(crc, [0, 0, 0, 0]);
        crc = UpdateOggCrc(crc, header[26..]);
        crc = UpdateOggCrc(crc, payload);
        return crc;
    }

    private static uint UpdateOggCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= (uint)value << 24;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x80000000) != 0
                    ? (crc << 1) ^ OggCrcPolynomial
                    : crc << 1;
            }
        }

        return crc;
    }

    private static byte[] BuildCommentPacket(string vendor)
    {
        var vendorBytes = Encoding.UTF8.GetBytes(vendor);
        var packet = new byte[1 + 6 + 4 + vendorBytes.Length + 4 + 1];
        packet[0] = 0x03;
        "vorbis"u8.CopyTo(packet.AsSpan(1, 6));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(7, 4), checked((uint)vendorBytes.Length));
        vendorBytes.CopyTo(packet.AsSpan(11, vendorBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(11 + vendorBytes.Length, 4), 0);
        packet[^1] = 0x01;
        return packet;
    }

    /// <summary>Streams decoded PCM directly to WAV while Shared drains the child and bounded diagnostics.</summary>
    /// <param name="ffmpeg">The existing resolved decoder executable.</param>
    /// <param name="oggPath">The completed owned scratch Ogg.</param>
    /// <param name="wavPath">The original final output path and overwrite policy.</param>
    /// <param name="cancellationToken">Cancels the exact child process and its diagnostic drain.</param>
    /// <returns>Whether FFmpeg exits successfully and the WAV exists, with the original failure or cancellation diagnostic.</returns>
    private static async Task<(bool Success, string Error)> TryDecodeOggToWavAsync(string ffmpeg, string oggPath, string wavPath,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-y -loglevel error -i \"{oggPath}\" -acodec pcm_s16le \"{wavPath}\"",
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            var result = await MediaProcessRunner.RunAsync(startInfo,
                    new MediaProcessOptions(completionGrace: TimeSpan.FromMinutes(2), diagnosticName: "ffmpeg"),
                    cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode == 0 && File.Exists(wavPath))
            {
                return (true, string.Empty);
            }

            var error = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"ffmpeg exited with code {result.ExitCode}"
                : result.StandardError.Trim();
            return (false, error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (false, "Cancelled");
        }
    }

    /// <summary>Streams the original Ogg remux into FFmpeg and returns borrowed PCM16 stdout with its Shared owner.</summary>
    /// <param name="input">The retained seekable VID1 cursor, used exclusively until this process retires.</param>
    /// <param name="trackIndex">The original audio occurrence; native playback selects zero.</param>
    /// <param name="ffmpeg">The resolved decoder executable.</param>
    /// <param name="inputOwner">Retains the protected input handle; a separate lease transfers to every process.</param>
    /// <param name="cancellationToken">The current decoder lifetime, retained until ordered retirement.</param>
    /// <returns>A borrowed output whose EOF includes successful process completion, and its retryable owner.</returns>
    internal static Task<(Stream Output, IAsyncDisposable Owner)> OpenPcm16StreamAsync(Stream input,
        int trackIndex, string ffmpeg, MediaInputOwner inputOwner, CancellationToken cancellationToken)
    {
        return OpenPcm16StreamCoreAsync(input, trackIndex, null, ffmpeg, inputOwner, cancellationToken);
    }

    /// <summary>Starts bounded PCM from previously validated headers without rescanning the container before Ogg output.</summary>
    /// <param name="input">The same retained seekable VID1 cursor, used exclusively until this process retires.</param>
    /// <param name="track">Unchanged headers and packet count from complete validation of this protected source.</param>
    /// <param name="ffmpeg">The resolved decoder executable.</param>
    /// <param name="inputOwner">Protects the original handle; a separate lease transfers to each initial or replay process.</param>
    /// <param name="cancellationToken">The current decoder lifetime, retained until ordered retirement.</param>
    /// <returns>Borrowed PCM16 stdout whose verified EOF includes successful process completion, and its retryable owner.</returns>
    internal static Task<(Stream Output, IAsyncDisposable Owner)> OpenPcm16StreamAsync(Stream input,
        Vid1AudioTrack track, string ffmpeg, MediaInputOwner inputOwner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        return OpenPcm16StreamCoreAsync(input, track.TrackIndex, track, ffmpeg, inputOwner, cancellationToken);
    }

    /// <summary>Retains the existing process, backpressure and cleanup policy for indexed or validated-metadata inputs.</summary>
    /// <param name="input">Borrowed seekable cursor protected by inputOwner until the producer and process drain.</param>
    /// <param name="trackIndex">Original language ordinal for the compatibility path.</param>
    /// <param name="track">Validated headers for immediate output, or null to retain the original complete validation scan.</param>
    /// <param name="ffmpeg">The resolved executable without changed decoder arguments.</param>
    /// <param name="inputOwner">Provides the independent lease transferred to the existing Shared process owner.</param>
    /// <param name="cancellationToken">Cancels producer, decoder output and ordered retirement.</param>
    /// <returns>The unchanged borrowed PCM stream and retryable process owner.</returns>
    private static async Task<(Stream Output, IAsyncDisposable Owner)> OpenPcm16StreamCoreAsync(Stream input,
        int trackIndex, Vid1AudioTrack? track, string ffmpeg, MediaInputOwner inputOwner,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(inputOwner);
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-loglevel", "error", "-f", "ogg", "-i", "pipe:0",
                     "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1" })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var lease = inputOwner.AcquireLease();
        try
        {
            var process = await StreamingMediaProcess.StartAsync(startInfo, (output, token) =>
            {
                string error;
                var written = track is null
                    ? TryWriteOggStream(input, trackIndex, output, out error, token)
                    : TryWriteOggStream(input, track, output, out error, token);
                token.ThrowIfCancellationRequested();
                if (!written)
                {
                    throw new InvalidDataException(error);
                }
                return Task.CompletedTask;
            }, options: new StreamingMediaProcessOptions(completionGrace: TimeSpan.FromMinutes(2),
                diagnosticName: "VID1 audio"), inputOwner: lease, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return (process.StandardOutput, process);
        }
        catch (Exception failure)
        {
            // StartAsync may reject pre-cancellation before accepting the lease. A retained process instead owns
            // that lease until retryable retirement completes; never release it beneath its Ogg producer.
            if (failure.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable)
            {
                try
                {
                    await lease.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = lease;
                    failure.Data["Vid1AudioExtractor.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Preserves the byte-array compatibility API while sharing process cancellation and bounded diagnostics.</summary>
    /// <param name="ffmpeg">The resolved decoder executable.</param>
    /// <param name="oggPath">Completed Ogg input.</param>
    /// <param name="pcmPath">Owned PCM scratch output.</param>
    /// <param name="error">The existing decoder failure diagnostic.</param>
    /// <returns>Whether PCM preparation succeeds.</returns>
    private static bool TryDecodeOggToPcm16(string ffmpeg, string oggPath, string pcmPath, out string error)
    {
        try
        {
            DecodeOggToPcm16Async(ffmpeg, oggPath, pcmPath, CancellationToken.None).GetAwaiter().GetResult();
            error = "";
            return true;
        }
        catch (IOException failure)
        {
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Produces the original signed PCM16 bytes while Shared owns the process and diagnostic drain.</summary>
    /// <param name="ffmpeg">The resolved decoder executable.</param>
    /// <param name="oggPath">Completed Ogg input.</param>
    /// <param name="pcmPath">Owned PCM scratch output.</param>
    /// <param name="cancellationToken">Cancels the process and waits for its exit before returning.</param>
    /// <returns>Completion after successful output, or an I/O failure carrying the bounded decoder diagnostic.</returns>
    private static async Task DecodeOggToPcm16Async(string ffmpeg, string oggPath, string pcmPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = $"-y -loglevel error -i \"{oggPath}\" -f s16le -acodec pcm_s16le \"{pcmPath}\"",
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var result = await MediaProcessRunner.RunAsync(startInfo,
            new MediaProcessOptions(completionGrace: TimeSpan.FromMinutes(2), diagnosticName: "ffmpeg"),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.ExitCode == 0 && File.Exists(pcmPath))
        {
            return;
        }

        throw new IOException(string.IsNullOrWhiteSpace(result.StandardError)
            ? $"ffmpeg exited with code {result.ExitCode}"
            : result.StandardError.Trim());
    }

    private static bool LooksLikeFramePayloadTag(Stream input, long offset)
    {
        if (offset > input.Length - 4)
        {
            return false;
        }

        Span<byte> tag = stackalloc byte[4];
        ReadAt(input, offset, tag);
        return tag.SequenceEqual("VIDD"u8) || tag.SequenceEqual("AUDD"u8);
    }

    private static bool IsZeroPaddingRange(Stream input, long start, long end,
        CancellationToken cancellationToken = default)
    {
        Span<byte> buffer = stackalloc byte[4096];
        while (start < end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, end - start);
            ReadAt(input, start, buffer[..count]);
            if (buffer[..count].IndexOfAnyExcept((byte)0) >= 0)
            {
                return false;
            }

            start += count;
        }

        return true;
    }

    private static bool IsFramePayloadTag(string tag)
    {
        return tag is "VIDD" or "AUDD";
    }

    private static bool LooksLikeVorbisPacket(byte[] packet, byte expectedType)
    {
        return packet.Length >= 7 &&
               packet[0] == expectedType &&
               packet.AsSpan(1, 6).SequenceEqual("vorbis"u8);
    }

    private static bool TryReadBitsLsb(ReadOnlySpan<byte> data, ref int bitOffset, int bitEnd, int bitCount,
        out int value)
    {
        value = 0;
        if (bitOffset + bitCount > bitEnd)
        {
            return false;
        }

        for (var i = 0; i < bitCount; i++)
        {
            var absoluteBit = bitOffset + i;
            var byteIndex = absoluteBit / 8;
            var bitIndex = absoluteBit % 8;
            value |= ((data[byteIndex] >> bitIndex) & 1) << i;
        }

        bitOffset += bitCount;
        return true;
    }

    private static int AlignToNextByte(int bitOffset)
    {
        return (bitOffset + 7) & ~7;
    }

    private static uint ReadUInt32BigEndian(Stream input, long offset)
    {
        Span<byte> value = stackalloc byte[4];
        ReadAt(input, offset, value);
        return BinaryPrimitives.ReadUInt32BigEndian(value);
    }

    /// <summary>Reads one bounded payload while leaving ownership of the source with its caller.</summary>
    /// <param name="input">The retained readable seekable source.</param>
    /// <param name="offset">The validated payload start.</param>
    /// <param name="size">The validated 16-bit packet byte count.</param>
    /// <returns>Only the requested packet's bytes.</returns>
    private static byte[] ReadPacket(Stream input, long offset, int size)
    {
        var packet = new byte[size];
        ReadAt(input, offset, packet);
        return packet;
    }

    /// <summary>Reads an exact bounded range, handling short reads without assuming one read fills a buffer.</summary>
    /// <param name="input">The borrowed readable seekable source.</param>
    /// <param name="offset">An already validated source offset.</param>
    /// <param name="destination">The bounded destination.</param>
    private static void ReadAt(Stream input, long offset, Span<byte> destination)
    {
        input.Position = offset;
        input.ReadExactly(destination);
    }

    /// <summary>Decodes only the bounded length prefix and validates the complete payload against its containing block.</summary>
    /// <param name="input">The borrowed readable seekable source.</param>
    /// <param name="offset">The length-prefix offset.</param>
    /// <param name="endOffset">The containing block's exclusive end.</param>
    /// <param name="packetDataOffset">The absolute payload start.</param>
    /// <param name="packetSize">The declared payload byte count.</param>
    /// <returns>Whether the prefix and payload fit the block.</returns>
    private static bool TryReadPacketHeader(Stream input, long offset, long endOffset,
        out long packetDataOffset, out int packetSize)
    {
        packetDataOffset = 0;
        packetSize = 0;
        if (offset < 0 || offset >= endOffset || endOffset > input.Length)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[3];
        ReadAt(input, offset, prefix[..1]);
        var count = ((prefix[0] & 0x0F) + 5 + 7) / 8;
        if (count > endOffset - offset)
        {
            return false;
        }

        if (count > 1)
        {
            ReadAt(input, offset + 1, prefix.Slice(1, count - 1));
        }
        if (!TryReadPacketPrefix(prefix[..count], out var headerBytes, out packetSize))
        {
            return false;
        }

        packetDataOffset = offset + headerBytes;
        return packetSize <= endOffset - packetDataOffset;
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

    private readonly record struct Vid1Chunk(
        string Tag,
        long Offset,
        int Size,
        long EndOffset);

    /// <summary>One dubbed-language audio track carried inside a VID1 container.</summary>
    internal sealed record Vid1AudioTrack(
        int TrackIndex,
        int SampleRate,
        int Channels,
        int TotalSamples,
        byte[] IdPacket,
        byte[] SetupPacket,
        List<byte[]> AudioPackets)
    {
        /// <summary>Packet count from a metadata-only scan; payload lists are populated only by compatibility reads.</summary>
        internal int AudioPacketCount { get; init; }
    }

    internal sealed record Vid1PcmAudio(
        byte[] Pcm16,
        int SampleRate,
        int Channels,
        int TotalSamples)
    {
        public int BytesPerSecond => SampleRate * Channels * 2;

        public TimeSpan Duration
        {
            get
            {
                if (TotalSamples > 0 && SampleRate > 0)
                {
                    return TimeSpan.FromSeconds((double)TotalSamples / SampleRate);
                }

                var seconds = BytesPerSecond > 0 ? (double)Pcm16.Length / BytesPerSecond : 0;
                return TimeSpan.FromSeconds(seconds);
            }
        }
    }

    public sealed record Vid1AudioProbeResult(
        string CodecName,
        int SampleRate,
        int Channels,
        int TotalSamples,
        int TrackIndex,
        int TrackCount)
    {
        public double? DurationSeconds => SampleRate > 0 && TotalSamples > 0
            ? TotalSamples / (double)SampleRate
            : null;
    }
}
