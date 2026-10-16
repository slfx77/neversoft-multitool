using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Extracts Sony ADS audio embedded inside PS2-style PSS private stream packets.
/// </summary>
public static class PssAudioExtractor
{
    private const byte PrivateStream1Id = 0xBD;
    private const byte PackHeaderId = 0xBA;
    private const byte ProgramStreamMapId = 0xBB;
    private const int StartCodePrefix = 0x000001;
    private const int AdsHeaderSize = 0x28;
    private const uint Pcm16Codec = 0x01;
    private const uint Pcm16CodecVariant = 0x80000001;
    private const uint PsxAdpcmCodec = 0x10;
    private const uint PsxAdpcmCodecVariant = 0x02;

    /// <summary>Inspects the first selected ADS stream in a PSS file without retaining decoded PCM.</summary>
    /// <param name="inputPath">The original PSS file opened and closed by this call.</param>
    /// <returns>Codec, channel and duration metadata, or null after ordinary input/format failure.</returns>
    /// <remarks>Selected ADS bytes use temporary disk storage. A marked retirement failure propagates with its
    /// exact owner instead of becoming null; the caller must retain it before releasing its original source.</remarks>
    public static PssAudioProbeResult? Probe(string inputPath) => Probe(inputPath, CancellationToken.None);

    /// <summary>Inspects the first selected ADS stream using the source workflow's cancellation token.</summary>
    /// <param name="inputPath">The original PSS file opened and closed by this call.</param>
    /// <param name="cancellationToken">Cancels packet scanning, selected ADS staging and channel counting.</param>
    /// <returns>The same metadata or null after ordinary input/format failure.</returns>
    /// <exception cref="OperationCanceledException">The requested source work is canceled.</exception>
    /// <remarks>Failed ADS retirement propagates the original failure with its retryable owner, including when
    /// cancellation is primary. The caller retains that owner until explicit cleanup succeeds.</remarks>
    internal static PssAudioProbeResult? Probe(string inputPath, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(inputPath);
            return Probe(stream, cancellationToken);
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex) && (ex is IOException or UnauthorizedAccessException))
        {
            return null;
        }
    }

    /// <summary>Inspects caller-owned PSS bytes through the same selected ADS probe used by file inputs.</summary>
    /// <param name="data">The borrowed encoded PSS bytes, which are neither copied nor changed.</param>
    /// <returns>The established metadata, or null after ordinary malformed/unsupported input.</returns>
    /// <exception cref="ArgumentNullException">The encoded byte array is null.</exception>
    /// <remarks>The temporary ADS stage closes before return. A marked retirement failure escapes with its
    /// exact owner for caller-managed retry; the supplied byte array remains caller-owned.</remarks>
    public static PssAudioProbeResult? Probe(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return Probe(stream);
    }

    /// <summary>Inspects selected PSS audio without requesting a complete encoded source array.</summary>
    /// <param name="source">The original borrowed occurrence whose source lease remains with the caller.</param>
    /// <param name="cancellationToken">Cancels original packet reads, ADS staging and channel counting.</param>
    /// <returns>The established first-stream metadata, or null after ordinary malformed input.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The source probe observes caller cancellation.</exception>
    /// <remarks>The readable source owner preserves original read errors and retains failed ADS cleanup ahead
    /// of its cursor. Marked owners must retire before the caller's source lease; compatibility OpenRead
    /// implementations may still buffer internally. This method never disposes the borrowed asset itself.</remarks>
    internal static PssAudioProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
        => AudioSourceInput.ExecuteReadable(source, input => Probe(input, cancellationToken), cancellationToken);

    /// <summary>Reads selected ADS metadata and first-end frame counts without whole decoded arrays.</summary>
    /// <param name="stream">The caller-owned PSS cursor, consumed through its complete packet listing.</param>
    /// <param name="cancellationToken">The original source token, or none for compatibility entry points.</param>
    /// <returns>The established codec/rate/channel/duration result, or null after ordinary malformed input.</returns>
    /// <exception cref="OperationCanceledException">The requested probe is canceled.</exception>
    /// <remarks>The borrowed cursor remains open. Selected temporary ADS storage retires before return;
    /// failed retirement preserves the original exception and ordered owner instead of returning null.</remarks>
    private static PssAudioProbeResult? Probe(Stream stream, CancellationToken cancellationToken = default)
    {
        AdsStream adsStream = default;
        var acquired = false;
        Exception? failure = null;
        try
        {
            if (!TryReadAdsStream(stream, out adsStream, out _, cancellationToken: cancellationToken))
            {
                return null;
            }
            acquired = true;
            var duration = GetDurationSeconds(adsStream, cancellationToken);
            if (adsStream.Codec is Pcm16Codec or Pcm16CodecVariant or PsxAdpcmCodec or PsxAdpcmCodecVariant &&
                duration is null)
            {
                return null;
            }
            return new PssAudioProbeResult(GetCodecName(adsStream.Codec), adsStream.SampleRate,
                adsStream.Channels, adsStream.Interleave) { DurationSeconds = duration };
        }
        catch (Exception error)
        {
            failure = error;
            if (AudioProcessRetirement.HasRetirement(error) ||
                error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            return null;
        }
        finally
        {
            if (acquired)
            {
                RetireAdsSnapshot(adsStream.Snapshot, failure);
            }
        }
    }

    /// <summary>Inspects private-audio support and source-clock facts without treating unknown or damaged tracks as silence.</summary>
    /// <param name="stream">The borrowed original readable PSS cursor, consumed in packet order and left open.</param>
    /// <param name="cancellationToken">Cancels packet reads, bounded ADS staging, and sample-layout validation.</param>
    /// <returns>The complete packet inventory and selected ADS result, with structurally admitted packet timestamp candidates when available.</returns>
    /// <exception cref="ArgumentNullException">The borrowed cursor is null.</exception>
    /// <exception cref="OperationCanceledException">Requested inspection is canceled.</exception>
    /// <exception cref="IOException">Original input, temporary ADS storage, or owned-stage retirement fails.</exception>
    /// <remarks>Compatibility probe and conversion methods retain their existing error policy. This stricter admission
    /// preserves non-format operational and retirement failures; format diagnostics are returned explicitly. A program
    /// stream map or unrecognized private packet prevents an audio-absence claim. Packet timestamp candidates do not
    /// establish semantic sample-zero timing, continuous decoded audio, or a common unwrapped clock epoch.</remarks>
    internal static PssPlaybackAudioInspection InspectForPlayback(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        var facts = new PssPlaybackPacketFacts();
        AdsStream adsStream = default;
        var acquired = false;
        Exception? failure = null;
        try
        {
            if (!TryReadAdsStream(stream, out adsStream, out var error, facts, cancellationToken))
            {
                return CreateMissingAdsPlaybackInspection(facts, error);
            }
            acquired = true;
            return ClassifyPlaybackAds(facts, adsStream, cancellationToken);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (acquired)
            {
                RetireAdsSnapshot(adsStream.Snapshot, failure);
            }
        }
    }

    /// <summary>Captures and classifies selected ADS audio once, retaining its bounded stage for later native-playback WAV preparation.</summary>
    /// <param name="stream">The borrowed original PSS cursor, consumed but never closed by this factory.</param>
    /// <param name="cancellationToken">Cancels packet demux, ADS staging, and metadata validation.</param>
    /// <returns>An owning preparation, including explicit non-admitted inventory results when no supported ADS writer exists.</returns>
    /// <exception cref="ArgumentNullException">The borrowed cursor is null.</exception>
    /// <exception cref="OperationCanceledException">The requested preparation is canceled.</exception>
    /// <exception cref="IOException">Input, ADS staging, or failed-admission retirement fails.</exception>
    /// <remarks>Success transfers the exact selected ADS stage. The caller must retire the preparation before its
    /// original source lease. Failed admission preserves the existing ordered retirement markers and original failure.</remarks>
    internal static PssPlaybackAudioPreparation PrepareForPlayback(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        var facts = new PssPlaybackPacketFacts();
        AdsStream adsStream = default;
        var ownsSnapshot = false;
        Exception? failure = null;
        try
        {
            if (!TryReadAdsStream(stream, out adsStream, out var error, facts, cancellationToken))
            {
                return new PssPlaybackAudioPreparation(CreateMissingAdsPlaybackInspection(facts, error));
            }
            ownsSnapshot = true;
            var inspection = ClassifyPlaybackAds(facts, adsStream, cancellationToken);
            Action<Stream, CancellationToken>? writer = null;
            if (inspection.State == PssPlaybackAudioState.SupportedAds)
            {
                writer = (output, token) => WritePreparedWave(adsStream, output, token);
            }
            var preparation = new PssPlaybackAudioPreparation(inspection, adsStream.Snapshot, writer);
            ownsSnapshot = false;
            return preparation;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (ownsSnapshot)
            {
                RetireAdsSnapshot(adsStream.Snapshot, failure);
            }
        }
    }

    /// <summary>Classifies the same admitted ADS stage for inspection and retained playback preparation.</summary>
    /// <param name="facts">The complete original packet inventory.</param>
    /// <param name="adsStream">The borrowed admitted header, body reader, and exact retained stage.</param>
    /// <param name="cancellationToken">Cancels bounded sample-layout validation.</param>
    /// <returns>Immutable support, original codec, prefix, and packet timestamp facts without transferring ownership.</returns>
    private static PssPlaybackAudioInspection ClassifyPlaybackAds(PssPlaybackPacketFacts facts, AdsStream adsStream,
        CancellationToken cancellationToken)
    {
        if (facts.IsTruncated || facts.HasMalformedPesHeader)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.Malformed,
                diagnostic: "PSS packet listing or PES timestamp header is malformed.", originalAdsCodec: adsStream.Codec);
        }
        if (facts.HasUnboundedPacket)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.OtherAudio,
                diagnostic: "Zero-length MPEG packet boundaries are not qualified for playback admission.", originalAdsCodec: adsStream.Codec);
        }
        var duration = GetDurationSeconds(adsStream, cancellationToken);
        var supported = adsStream.Codec is Pcm16Codec or Pcm16CodecVariant or PsxAdpcmCodec or PsxAdpcmCodecVariant;
        var metadata = new PssAudioProbeResult(GetCodecName(adsStream.Codec), adsStream.SampleRate,
            adsStream.Channels, adsStream.Interleave) { DurationSeconds = duration };
        if (supported && duration is null)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.Malformed,
                diagnostic: "Selected ADS data does not contain complete nonempty sample frames.", originalAdsCodec: adsStream.Codec);
        }
        return CreatePlaybackInspection(facts,
            supported ? PssPlaybackAudioState.SupportedAds : PssPlaybackAudioState.UnsupportedAds, metadata,
            supported ? null : $"Unsupported ADS codec 0x{adsStream.Codec:X8}",
            supported ? facts.GetAdsPresentationTimestamp(adsStream.Codec, adsStream.Channels, adsStream.Interleave) : null,
            adsStream.Codec);
    }

    /// <summary>Validates and writes the established PCM16 WAV from a retained ADS body without repeating original demux.</summary>
    /// <param name="adsStream">The prepared immutable ADS metadata and bounded body reader.</param>
    /// <param name="output">The borrowed writable stream positioned at the intended WAV start, left open.</param>
    /// <param name="cancellationToken">Cancels sample counting, bounded reads, and output writes.</param>
    /// <exception cref="ArgumentException">The destination is not writable or complete samples exceed the established output limit.</exception>
    /// <exception cref="NotSupportedException">The selected codec is not an implemented ADS writer.</exception>
    /// <exception cref="OperationCanceledException">The requested WAV production is canceled.</exception>
    /// <exception cref="IOException">The prepared ADS stage or borrowed destination fails.</exception>
    private static void WritePreparedWave(AdsStream adsStream, Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!output.CanWrite)
        {
            throw new ArgumentException("Prepared PSS WAV output must be writable.", nameof(output));
        }
        long[]? channelFrames = null;
        long samples;
        switch (adsStream.Codec)
        {
            case Pcm16Codec:
            case Pcm16CodecVariant:
                samples = adsStream.Body.CountPcmSamples(cancellationToken);
                break;
            case PsxAdpcmCodec:
            case PsxAdpcmCodecVariant:
                channelFrames = adsStream.Body.CountAdpcmFrames(cancellationToken);
                samples = channelFrames.Max() * adsStream.Channels;
                break;
            default:
                throw new NotSupportedException($"Unsupported ADS codec 0x{adsStream.Codec:X8}");
        }
        ValidateOutputSampleCount(samples, adsStream.Channels);
        cancellationToken.ThrowIfCancellationRequested();
        WavWriter.WritePcm16Header(output, adsStream.SampleRate, adsStream.Channels, samples / adsStream.Channels);
        if (channelFrames is null)
        {
            adsStream.Body.WritePcm16(output, cancellationToken);
        }
        else
        {
            adsStream.Body.WriteAdpcm(output, channelFrames, cancellationToken);
        }
    }

    /// <summary>Classifies a missing or rejected ADS stream without reducing an incomplete or unclassified listing to silence.</summary>
    /// <param name="facts">The completed bounded packet-walk observations.</param>
    /// <param name="error">The established ordinary selected-ADS format diagnostic.</param>
    /// <returns>Malformed, other-audio, or confirmed-absence metadata with the original native identities.</returns>
    private static PssPlaybackAudioInspection CreateMissingAdsPlaybackInspection(PssPlaybackPacketFacts facts, string error)
    {
        if (facts.IsTruncated || facts.HasMalformedPesHeader || !facts.HasPackets || facts.SelectedPrivateStreamId is not null)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.Malformed, diagnostic: error);
        }
        if (facts.HasUnboundedPacket)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.OtherAudio,
                diagnostic: "Zero-length MPEG packet boundaries are not qualified for playback admission.");
        }
        if (facts.HasOtherAudioLikePackets)
        {
            return CreatePlaybackInspection(facts, PssPlaybackAudioState.OtherAudio,
                diagnostic: "Audio-like MPEG packets require interpretation outside the selected ADS adapter.");
        }
        return CreatePlaybackInspection(facts, PssPlaybackAudioState.Absent);
    }

    /// <summary>Copies bounded inspection facts into an immutable playback-admission result.</summary>
    /// <param name="facts">The completed packet walk, without retained packet buffers.</param>
    /// <param name="state">The selected support or diagnostic state.</param>
    /// <param name="audio">Validated selected ADS metadata, when available.</param>
    /// <param name="diagnostic">The ordinary format or unsupported-codec diagnostic.</param>
    /// <param name="adsTimestamp">A structurally admitted header-bearing ADS packet PTS candidate, not verified sample-zero timing.</param>
    /// <param name="originalAdsCodec">The exact admitted original ADS codec or revision, or null without a valid header.</param>
    /// <returns>The source identities and conservative clock facts without owning any source or temporary stage.</returns>
    private static PssPlaybackAudioInspection CreatePlaybackInspection(PssPlaybackPacketFacts facts,
        PssPlaybackAudioState state, PssAudioProbeResult? audio = null, string? diagnostic = null, long? adsTimestamp = null,
        uint? originalAdsCodec = null)
    {
        return new PssPlaybackAudioInspection
        {
            State = state,
            Audio = audio,
            OriginalAdsCodec = originalAdsCodec,
            Diagnostic = diagnostic,
            SelectedPrivateStreamId = facts.SelectedPrivateStreamId,
            FirstVideoStreamId = facts.FirstVideoStreamId,
            HasOtherAudioLikePackets = facts.HasOtherAudioLikePackets,
            HasAdditionalPrivateAudioStreams = facts.HasAdditionalPrivateAudioStreams,
            HasAdditionalVideoStreams = facts.HasAdditionalVideoStreams,
            HasEnginePrivatePrefix = state != PssPlaybackAudioState.Malformed && facts.HasEnginePrivatePrefix,
            FirstVideoPresentationTimestamp90Khz = facts.FirstVideoPresentationTimestamp90Khz,
            FirstAdsPresentationTimestamp90Khz = adsTimestamp
        };
    }

    /// <summary>Converts the first selected ADS stream to the existing filename-derived WAV output.</summary>
    /// <param name="inputPath">The original PSS file, opened and closed during conversion.</param>
    /// <param name="outputDir">The direct WAV output directory, created after input/output validation.</param>
    /// <returns>A success result counting one WAV, or the established ordinary conversion diagnostic.</returns>
    /// <remarks>Validation precedes destination admission; writing retains the existing overwrite/partial-file
    /// policy. Retryable ADS cleanup escapes result normalization with its owner and any completed WAV result.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
    {
        var outputPath = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(inputPath) + ".wav");

        try
        {
            using var stream = File.OpenRead(inputPath);
            return WriteWavFromStream(stream, outputPath);
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex))
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Converts borrowed PSS bytes through the same bounded ADS implementation as file inputs.</summary>
    /// <param name="data">The original encoded bytes, borrowed without a second whole-container copy.</param>
    /// <param name="stem">The caller's output basename, used unchanged with a WAV extension.</param>
    /// <param name="outputDir">The direct output directory created after complete sample validation.</param>
    /// <returns>A result counting one successful WAV, or the ordinary codec/output diagnostic.</returns>
    /// <exception cref="ArgumentNullException">The encoded byte array is null.</exception>
    /// <remarks>The supplied array remains caller-owned. A marked ADS retirement failure propagates its
    /// owner and retains an already closed WAV result; cleanup retry does not repeat conversion.</remarks>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        var outputPath = Path.Combine(outputDir, stem + ".wav");
        using var stream = new MemoryStream(data, false);
        return WriteWavFromStream(stream, outputPath);
    }

    /// <summary>Captures one source without a whole-container array before running the existing ADS decoder.</summary>
    /// <param name="source">The original borrowed asset retained by its caller through any failed input retirement.</param>
    /// <param name="stem">The existing preplanned output basename, including disambiguated physical inputs.</param>
    /// <param name="outputDir">The unchanged WAV destination.</param>
    /// <param name="cancellationToken">Cancels bounded source/ADS capture, channel counting, decoding and output writes.</param>
    /// <returns>The original codec/output result, counting one successful WAV as one sample.</returns>
    /// <exception cref="ArgumentNullException">The original source is null.</exception>
    /// <exception cref="InvalidDataException">A known archive entry exceeds its original 2 GB limit.</exception>
    /// <exception cref="OperationCanceledException">Capture or conversion is canceled.</exception>
    /// <exception cref="IOException">Original input access, snapshot storage or owned-input retirement fails.</exception>
    /// <remarks>
    /// Original cursor retirement precedes decoding, so source failures retain their identity outside codec
    /// normalization. Failed input/snapshot retirement uses AudioSourceInput's existing markers and source-last
    /// caller ownership. Selected ADS bytes use one additional delete-on-close Shared disk stage; channel
    /// windows and PCM writes are bounded. Sources implementing only ReadBytes retain backend buffering.
    /// WAV output still uses original direct-overwrite/partial-output policy after full sample validation.
    /// </remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(source, cancellationToken);
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = WriteWavFromStream(snapshot.Stream, Path.Combine(outputDir, stem + ".wav"), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            AudioSourceInput.RetireSnapshot(snapshot, failure, result);
        }
    }

    /// <summary>Maps the bounded ADS conversion to the existing one-WAV operation result.</summary>
    /// <param name="stream">The complete borrowed PSS cursor, which remains open.</param>
    /// <param name="outputPath">The preplanned direct WAV destination.</param>
    /// <param name="cancellationToken">The original source job token, or none for compatibility callers.</param>
    /// <returns>The established success count or ordinary decoder/output error.</returns>
    /// <exception cref="OperationCanceledException">The requested conversion is canceled.</exception>
    /// <remarks>Retryable ADS retirement propagates with its owner rather than becoming an unowned error result.</remarks>
    private static AudioConvertResult WriteWavFromStream(Stream stream, string outputPath,
        CancellationToken cancellationToken = default)
    {
        return TryWriteWav(stream, outputPath, out var error, cancellationToken)
            ? new AudioConvertResult { Success = true, SamplesWritten = 1 }
            : new AudioConvertResult { ErrorMessage = error };
    }

    /// <summary>Converts an original PSS path while preserving cancellation and failed ADS cleanup ownership.</summary>
    /// <param name="inputPath">The original file opened and closed by this call.</param>
    /// <param name="outputPath">The caller's direct WAV destination, opened only after complete sample validation.</param>
    /// <param name="error">The established ordinary input, decoder or output diagnostic on false.</param>
    /// <param name="cancellationToken">Cancels packet scanning, staged reads and direct PCM output.</param>
    /// <returns>True after the complete WAV and initial ADS retirement succeed; false after ordinary failure.</returns>
    /// <exception cref="OperationCanceledException">The requested conversion is canceled.</exception>
    /// <remarks>Marked retirement errors escape bool normalization. A completed output result remains attached
    /// to cleanup failure so explicit retirement can retry without decoding or writing again.</remarks>
    internal static bool TryWriteWav(string inputPath, string outputPath, out string error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(inputPath);
            return TryWriteWav(stream, outputPath, out error, cancellationToken);
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex) &&
            !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Validates the complete selected ADS stream before admitting bounded direct WAV output.</summary>
    /// <param name="stream">The borrowed PSS cursor, including forward-only readable inputs; it remains open.</param>
    /// <param name="outputPath">The directly overwritten destination, opened only after complete sample validation.</param>
    /// <param name="error">The established ordinary parse, decoder or output diagnostic on false.</param>
    /// <param name="cancellationToken">Checked at packet, channel-block and output boundaries.</param>
    /// <returns>True only after the complete WAV closes and initial ADS retirement succeeds.</returns>
    /// <exception cref="OperationCanceledException">The requested conversion is canceled.</exception>
    /// <remarks>Malformed or unsupported input leaves prior output untouched. After writing begins, output
    /// failure or cancellation retains the direct partial-file policy. Failed ADS cleanup propagates its exact
    /// owner; a previously closed successful WAV is preserved for the caller's terminal-result handling.</remarks>
    internal static bool TryWriteWav(Stream stream, string outputPath, out string error,
        CancellationToken cancellationToken = default)
    {
        AdsStream adsStream = default;
        var acquired = false;
        var succeeded = false;
        Exception? failure = null;
        try
        {
            if (!TryReadAdsStream(stream, out adsStream, out error, cancellationToken: cancellationToken))
            {
                return false;
            }
            acquired = true;
            long[]? channelFrames = null;
            long samples;
            switch (adsStream.Codec)
            {
                case Pcm16Codec:
                case Pcm16CodecVariant:
                    samples = adsStream.Body.CountPcmSamples(cancellationToken);
                    break;
                case PsxAdpcmCodec:
                case PsxAdpcmCodecVariant:
                    channelFrames = adsStream.Body.CountAdpcmFrames(cancellationToken);
                    samples = channelFrames.Max() * adsStream.Channels;
                    break;
                default:
                    error = $"Unsupported ADS codec 0x{adsStream.Codec:X8}";
                    return false;
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
            ValidateOutputSampleCount(samples, adsStream.Channels);
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            using (var output = File.Create(outputPath))
            {
                WavWriter.WritePcm16Header(output, adsStream.SampleRate, adsStream.Channels, samples / adsStream.Channels);
                if (channelFrames is null)
                {
                    adsStream.Body.WritePcm16(output, cancellationToken);
                }
                else
                {
                    adsStream.Body.WriteAdpcm(output, channelFrames, cancellationToken);
                }
            }
            succeeded = true;
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            if (AudioProcessRetirement.HasRetirement(ex) ||
                ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            error = ex.Message;
            return false;
        }
        finally
        {
            if (acquired)
            {
                RetireAdsSnapshot(adsStream.Snapshot, failure, succeeded
                    ? new AudioConvertResult { Success = true, SamplesWritten = 1 } : null);
            }
        }
    }

    /// <summary>Demultiplexes the first selected private stream into one bounded temporary ADS stage.</summary>
    /// <param name="stream">The borrowed PSS cursor consumed in packet order without requiring seeking.</param>
    /// <param name="adsStream">The owning selected snapshot and borrowed bounded body reader on success.</param>
    /// <param name="error">The established ordinary parse/staging diagnostic on false.</param>
    /// <param name="playbackFacts">Optional strict playback inventory; null retains compatibility error normalization.</param>
    /// <param name="cancellationToken">Checked around packet reads, stage writes and admission.</param>
    /// <returns>True for an admitted ADS header and positive clamped body; false after ordinary failure.</returns>
    /// <exception cref="OperationCanceledException">The requested packet scan or staging is canceled.</exception>
    /// <remarks>The first private-stream identity is fixed before header discovery. SShd must occur within one
    /// packet payload; later header/body bytes may span packets. Success transfers the exact stage to adsStream.
    /// Failed stage retirement escapes with an ordered owner before any outer source can retire.</remarks>
    private static bool TryReadAdsStream(Stream stream, out AdsStream adsStream, out string error,
        PssPlaybackPacketFacts? playbackFacts = null, CancellationToken cancellationToken = default)
    {
        adsStream = default;
        SeekableInputSnapshot? snapshot = null;
        Exception? failure = null;
        try
        {
            var sawAdsHeader = false;
            snapshot = SeekableInputSnapshot.CreateGenerated((adsBytes, token) =>
            {
                byte? audioStreamId = null;
                while (TryReadNextPacket(stream, out var streamId, out var packet, playbackFacts, token))
                {
                    token.ThrowIfCancellationRequested();
                    playbackFacts?.ObservePacket(streamId, packet);
                    if (streamId != PrivateStream1Id)
                    {
                        continue;
                    }
                    if (!TryFindPrivateAudioPayload(packet, out var candidateStreamId, out var payload))
                    {
                        playbackFacts?.ObserveUnrecognizedPrivatePacket();
                        continue;
                    }
                    playbackFacts?.ObservePrivateAudio(candidateStreamId, packet, payload);
                    audioStreamId ??= candidateStreamId;
                    if (candidateStreamId != audioStreamId.Value)
                    {
                        continue;
                    }
                    if (!sawAdsHeader)
                    {
                        var adsOffset = payload.IndexOf("SShd"u8);
                        if (adsOffset < 0)
                        {
                            continue;
                        }
                        playbackFacts?.ObserveAdsHeader(packet, payload, adsOffset);
                        adsBytes.Write(payload[adsOffset..]);
                        sawAdsHeader = true;
                    }
                    else
                    {
                        adsBytes.Write(payload);
                    }
                }
                token.ThrowIfCancellationRequested();
            }, int.MaxValue, cancellationToken);
            if (!sawAdsHeader)
            {
                throw new InvalidDataException("PSS private-stream audio header not found");
            }
            if (!TryParseAdsStream(snapshot, out adsStream, out error))
            {
                throw new InvalidDataException(error);
            }
            snapshot = null; // The parsed ADS record now owns this exact completed stage.
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            PromoteGeneratedRetirement(ex);
            if (AudioProcessRetirement.HasRetirement(ex) ||
                ex is OperationCanceledException && cancellationToken.IsCancellationRequested ||
                playbackFacts is not null && ex is not InvalidDataException)
            {
                throw;
            }
            error = ex.Message;
            return false;
        }
        finally
        {
            if (snapshot is not null)
            {
                RetireAdsSnapshot(snapshot, failure);
            }
        }
    }

    /// <summary>Parses and validates the forty-byte ADS header without taking ownership of its stage.</summary>
    /// <param name="snapshot">The completed selected ADS stage retained by the caller throughout admission.</param>
    /// <param name="adsStream">The admitted metadata, borrowed bounded body reader and same snapshot on success.</param>
    /// <param name="error">The established header or body validation diagnostic on false.</param>
    /// <returns>Whether existing field rules and a positive declared/available body extent are satisfied.</returns>
    /// <exception cref="IOException">The admitted seekable stage cannot supply its complete header.</exception>
    /// <remarks>Body size is clamped to available bytes. The caller retains the snapshot on both outcomes and
    /// must either transfer it to the successful stream record or retire it after failed admission.</remarks>
    private static bool TryParseAdsStream(SeekableInputSnapshot snapshot, out AdsStream adsStream, out string error)
    {
        adsStream = default;

        if (snapshot.Length < AdsHeaderSize)
        {
            error = "ADS header is truncated";
            return false;
        }

        Span<byte> adsBytes = stackalloc byte[AdsHeaderSize];
        snapshot.Stream.Position = 0;
        snapshot.Stream.ReadExactly(adsBytes);
        if (!adsBytes[..4].SequenceEqual("SShd"u8) ||
            !adsBytes.Slice(0x20, 4).SequenceEqual("SSbd"u8))
        {
            error = "Embedded ADS header is invalid";
            return false;
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(adsBytes.Slice(4, 4));
        var codec = BinaryPrimitives.ReadUInt32LittleEndian(adsBytes.Slice(8, 4));
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(adsBytes.Slice(0x0C, 4));
        var channels = BinaryPrimitives.ReadInt32LittleEndian(adsBytes.Slice(0x10, 4));
        var interleave = BinaryPrimitives.ReadInt32LittleEndian(adsBytes.Slice(0x14, 4));
        var bodySize = BinaryPrimitives.ReadInt32LittleEndian(adsBytes.Slice(0x24, 4));

        if (headerSize < 0x18 || headerSize > 0x20)
        {
            error = $"Unsupported ADS header size 0x{headerSize:X}";
            return false;
        }

        if (sampleRate <= 0 || sampleRate > 192000)
        {
            error = $"Invalid ADS sample rate {sampleRate}";
            return false;
        }

        if (channels <= 0 || channels > 8)
        {
            error = $"Invalid ADS channel count {channels}";
            return false;
        }

        if (channels > 1 &&
            codec is Pcm16Codec or Pcm16CodecVariant or PsxAdpcmCodec or PsxAdpcmCodecVariant &&
            (interleave <= 0 || (long)channels * interleave > int.MaxValue))
        {
            error = $"Invalid ADS interleave {interleave} for {channels} channels";
            return false;
        }

        if (bodySize <= 0)
        {
            error = "ADS body size is invalid";
            return false;
        }

        var availableBodySize = (int)Math.Min(bodySize, snapshot.Length - AdsHeaderSize);
        if (availableBodySize <= 0)
        {
            error = "ADS body is empty";
            return false;
        }

        adsStream = new AdsStream(
            codec,
            sampleRate,
            channels,
            interleave,
            new PssAdsBodyReader(snapshot.Stream, availableBodySize, channels, interleave), snapshot);
        error = "";
        return true;
    }

    /// <summary>Counts the established presentation duration without allocating complete decoded channels.</summary>
    /// <param name="adsStream">The admitted ADS metadata and selected staged body, borrowed throughout counting.</param>
    /// <param name="cancellationToken">Checked before PCM arithmetic and around bounded ADPCM flag reads.</param>
    /// <returns>The longest first-end ADPCM duration or complete PCM-frame duration; otherwise null.</returns>
    /// <exception cref="OperationCanceledException">The requested duration scan is canceled.</exception>
    /// <exception cref="IOException">The staged ADPCM body cannot supply an admitted complete block.</exception>
    private static double? GetDurationSeconds(AdsStream adsStream, CancellationToken cancellationToken)
    {
        if (adsStream.SampleRate <= 0 || adsStream.Channels <= 0)
        {
            return null;
        }

        double? frames = adsStream.Codec switch
        {
            Pcm16Codec or Pcm16CodecVariant => CountInterleavedPcmFrames(
                adsStream.Body,
                adsStream.Channels, cancellationToken),
            PsxAdpcmCodec or PsxAdpcmCodecVariant =>
                adsStream.Body.CountAdpcmFrames(cancellationToken).Max(),
            _ => null
        };

        return frames is > 0 ? frames.Value / adsStream.SampleRate : null;
    }

    /// <summary>Counts complete PCM frames while retaining the established unknown-duration rule.</summary>
    /// <param name="body">The borrowed selected body whose layout supplies the exact emitted-pair count.</param>
    /// <param name="channels">The validated original channel count.</param>
    /// <param name="cancellationToken">Cancels metadata/preflight admission before bounded channel arithmetic.</param>
    /// <returns>The positive complete frame count, or null for empty or incomplete presentation.</returns>
    /// <exception cref="OperationCanceledException">The requested count is canceled.</exception>
    private static long? CountInterleavedPcmFrames(PssAdsBodyReader body, int channels,
        CancellationToken cancellationToken)
    {
        var samples = body.CountPcmSamples(cancellationToken);
        return samples > 0 && samples % channels == 0
            ? samples / channels
            : null;
    }

    /// <summary>Finds the existing A0-AF private-audio prefix within the first thirty-two packet bytes.</summary>
    /// <param name="packet">The bounded caller-owned MPEG packet, inspected without copying.</param>
    /// <param name="audioStreamId">The original private-stream identifier when a matching prefix is found.</param>
    /// <param name="payload">A borrowed span following that prefix, valid while packet remains alive.</param>
    /// <returns>True for the first matching prefix; otherwise false with default output values.</returns>
    private static bool TryFindPrivateAudioPayload(
        byte[] packet,
        out byte audioStreamId,
        out ReadOnlySpan<byte> payload)
    {
        var searchLength = Math.Min(packet.Length, 32);
        for (var i = 0; i <= searchLength - 3; i++)
        {
            var candidate = packet[i];
            if (candidate is < 0xA0 or > 0xAF)
            {
                continue;
            }

            if (packet[i + 1] != 0x00 || packet[i + 2] != 0x00)
            {
                continue;
            }

            audioStreamId = candidate;
            payload = packet.AsSpan(i + 3);
            return true;
        }

        audioStreamId = 0;
        payload = default;
        return false;
    }

    /// <summary>Reads one MPEG/private packet with a UInt16 payload bound and legal short-read completion.</summary>
    /// <param name="stream">The borrowed readable PSS cursor, advanced without being closed.</param>
    /// <param name="streamId">The accepted MPEG stream identifier when a complete packet is returned.</param>
    /// <param name="packet">At most 65,535 newly owned bytes, or an empty/truncated packet on false.</param>
    /// <param name="playbackFacts">Optional playback collector notified when a declared packet is truncated.</param>
    /// <param name="cancellationToken">Cancels prefix scanning, payload reads and pack stuffing.</param>
    /// <returns>True for one complete packet; false at EOF or a truncated declared packet.</returns>
    /// <exception cref="OperationCanceledException">The requested packet scan is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails while supplying packet bytes.</exception>
    private static bool TryReadNextPacket(Stream stream, out byte streamId, out byte[] packet,
        PssPlaybackPacketFacts? playbackFacts, CancellationToken cancellationToken)
    {
        packet = [];
        streamId = 0;

        while (TrySeekNextStartCode(stream, out streamId, cancellationToken))
        {
            switch (streamId)
            {
                case PackHeaderId:
                    if (!TrySkipPackHeader(stream, cancellationToken))
                    {
                        playbackFacts?.MarkTruncated();
                        return false;
                    }

                    continue;

                case ProgramStreamMapId:
                case PrivateStream1Id:
                case >= 0xBC and <= 0xEF:
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var packetLength = ReadUInt16BigEndian(stream);
                        if (packetLength < 0)
                        {
                            playbackFacts?.MarkTruncated();
                            return false;
                        }

                        packet = new byte[packetLength];
                        if (!TryReadExactly(stream, packet, cancellationToken))
                        {
                            playbackFacts?.MarkTruncated();
                            return false;
                        }

                        return true;
                    }

                default:
                    continue;
            }
        }

        return false;
    }

    /// <summary>Skips the ten-byte pack header and its declared stuffing bytes.</summary>
    /// <param name="stream">The borrowed original cursor positioned after a pack start code.</param>
    /// <param name="cancellationToken">Cancels bounded header and stuffing reads.</param>
    /// <returns>Whether the complete declared header and stuffing were available.</returns>
    /// <exception cref="OperationCanceledException">The requested packet scan is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails while supplying header or stuffing bytes.</exception>
    private static bool TrySkipPackHeader(Stream stream, CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[10];
        if (!TryReadExactly(stream, header, cancellationToken))
        {
            return false;
        }

        var stuffingLength = header[9] & 0x07;
        return SkipBytes(stream, stuffingLength, cancellationToken);
    }

    /// <summary>Finds the three-byte start-code prefix without retaining skipped container bytes.</summary>
    /// <param name="stream">The borrowed original readable cursor; no seek support is required.</param>
    /// <param name="streamId">The following stream identifier on success, otherwise zero.</param>
    /// <param name="cancellationToken">Cancels scanning long ranges without a start code.</param>
    /// <returns>Whether a complete prefix and following identifier were read before EOF.</returns>
    /// <exception cref="OperationCanceledException">The requested prefix scan is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails while supplying bytes.</exception>
    private static bool TrySeekNextStartCode(Stream stream, out byte streamId, CancellationToken cancellationToken)
    {
        streamId = 0;
        var state = 0x00FFFFFF;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nextByte = stream.ReadByte();
            if (nextByte < 0)
            {
                return false;
            }

            state = ((state << 8) | (nextByte & 0xFF)) & 0x00FFFFFF;
            if (state != StartCodePrefix)
            {
                continue;
            }

            var id = stream.ReadByte();
            if (id < 0)
            {
                return false;
            }

            streamId = (byte)id;
            return true;
        }
    }

    /// <summary>Reads the declared two-byte MPEG packet length without closing its source cursor.</summary>
    /// <param name="stream">The borrowed cursor positioned at the packet-length field.</param>
    /// <returns>The unsigned big-endian length, or minus one if either byte is unavailable.</returns>
    /// <exception cref="IOException">The original cursor fails while supplying either byte.</exception>
    private static int ReadUInt16BigEndian(Stream stream)
    {
        var high = stream.ReadByte();
        var low = stream.ReadByte();
        return high < 0 || low < 0 ? -1 : (high << 8) | low;
    }

    /// <summary>Skips validated pack stuffing with a seek or a bounded forward-read buffer.</summary>
    /// <param name="stream">The borrowed original cursor, left immediately after available skipped bytes.</param>
    /// <param name="bytesToSkip">The nonnegative declared stuffing extent.</param>
    /// <param name="cancellationToken">Cancels admission and forward-only reads.</param>
    /// <returns>Whether the requested bytes were available; nonpositive extents succeed without movement.</returns>
    /// <exception cref="OperationCanceledException">The requested skip is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails while seeking or reading.</exception>
    private static bool SkipBytes(Stream stream, int bytesToSkip, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytesToSkip <= 0)
        {
            return true;
        }

        if (stream.CanSeek)
        {
            if (stream.Position + bytesToSkip > stream.Length)
            {
                return false;
            }

            stream.Position += bytesToSkip;
            return true;
        }

        Span<byte> buffer = stackalloc byte[256];
        var remaining = bytesToSkip;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer[..Math.Min(buffer.Length, remaining)]);
            if (read <= 0)
            {
                return false;
            }

            remaining -= read;
        }

        return true;
    }

    /// <summary>Fills a borrowed packet/header window across legal short reads without accepting a truncated tail.</summary>
    /// <param name="stream">The borrowed original PSS cursor, which remains open.</param>
    /// <param name="destination">The exact bounded extent to fill; a false result may leave a partial prefix.</param>
    /// <param name="cancellationToken">Checked before and after every actual read.</param>
    /// <returns>Whether all requested bytes arrived before EOF.</returns>
    /// <exception cref="OperationCanceledException">The requested read is canceled.</exception>
    /// <exception cref="IOException">The original cursor fails while supplying bytes.</exception>
    private static bool TryReadExactly(Stream stream, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(destination);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return false;
            }
            destination = destination[read..];
        }
        return true;
    }

    /// <summary>Preserves the original exact-PCM complete-frame and runtime-array limits before output is opened.</summary>
    /// <param name="samples">The original interleaved sample extent, preserving the former WAV parameter name.</param>
    /// <param name="channels">The admitted channel count.</param>
    /// <exception cref="ArgumentException">The extent is incomplete or exceeds the original PCM byte-array limit.</exception>
    private static void ValidateOutputSampleCount(long samples, int channels)
    {
        if (samples % channels != 0)
        {
            throw new ArgumentException(
                $"Sample count {samples} does not contain whole {channels}-channel PCM frames.", nameof(samples));
        }
        var dataSize = samples * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Transfers a failed generated-stage owner into the existing ordered audio retirement chain.</summary>
    /// <param name="failure">The original failure after Shared has published its cleanup diagnostics and owner.</param>
    /// <remarks>When present, the exact generated owner moves behind any earlier process prerequisite. Its raw
    /// marker is removed only after transfer, preventing a second independent projection of the same owner.</remarks>
    private static void PromoteGeneratedRetirement(Exception failure)
    {
        const string generatedKey = "SeekableInputSnapshot.InputRetirement";
        if (failure.Data[generatedKey] is not IDisposable owner)
        {
            return;
        }
        RetainAdsPrerequisite(failure, new ExploreArchiveOwner(owner));
        // Ownership has moved into the ordered chain; do not expose a second independently projected owner.
        failure.Data.Remove(generatedKey);
    }

    /// <summary>Retires selected ADS storage before outer input prerequisites and preserves completed WAV results.</summary>
    /// <param name="snapshot">The exact completed selected ADS owner to close or retain for retry.</param>
    /// <param name="failure">The original decoding/output failure, or null after normal processing.</param>
    /// <param name="result">An already closed successful WAV result retained when ADS retirement fails.</param>
    /// <remarks>An existing upstream owner retains this snapshot without an early disposal attempt. Otherwise
    /// cleanup is attempted once; failure rethrows the original primary with the exact retryable owner and
    /// independent cleanup diagnostics. Explicit retry closes storage without repeating conversion.</remarks>
    private static void RetireAdsSnapshot(SeekableInputSnapshot snapshot, Exception? failure,
        AudioConvertResult? result = null)
    {
        if (failure is not null && AudioProcessRetirement.HasRetirement(failure))
        {
            RetainAdsPrerequisite(failure, new ExploreArchiveOwner(snapshot));
            return;
        }
        try { snapshot.Dispose(); }
        catch (Exception cleanup)
        {
            var primary = failure ?? cleanup;
            RetainAdsPrerequisite(primary, new ExploreArchiveOwner(snapshot));
            if (failure is not null && !ReferenceEquals(failure, cleanup))
            {
                primary.Data["PssAudioExtractor.AdsCleanupFailure"] = cleanup;
            }
            if (result is not null)
            {
                primary.Data["AudioSourceInput.OperationResult"] = result;
            }
            ExceptionDispatchInfo.Throw(primary);
        }
    }

    /// <summary>Appends an exact ADS prerequisite to the existing ordered retirement marker without disposing it.</summary>
    /// <param name="failure">The original fully published failure carrying any earlier prerequisite owner.</param>
    /// <param name="owner">The exact generated-stage or completed ADS owner transferred to the failure.</param>
    /// <remarks>The caller must not independently dispose the transferred owner; downstream retirement retains
    /// it before any original source lease and retries only unfinished cleanup.</remarks>
    private static void RetainAdsPrerequisite(Exception failure, IAsyncDisposable owner)
    {
        if (!AudioProcessRetirement.RetainPrerequisite(failure, owner))
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        }
    }

    /// <summary>Formats the established ADS codec label without altering its invariant format identifier.</summary>
    /// <param name="codec">The original ADS codec or revision value.</param>
    /// <returns>The known PCM16LE/PSX-ADPCM label, or a hexadecimal label for an unknown value.</returns>
    private static string GetCodecName(uint codec)
    {
        return codec switch
        {
            Pcm16Codec or Pcm16CodecVariant => "ADS PCM16LE",
            PsxAdpcmCodec or PsxAdpcmCodecVariant => "ADS PSX-ADPCM",
            _ => $"ADS 0x{codec:X8}"
        };
    }

    private readonly record struct AdsStream(
        uint Codec,
        int SampleRate,
        int Channels,
        int Interleave,
        PssAdsBodyReader Body,
        SeekableInputSnapshot Snapshot);

    public sealed record PssAudioProbeResult(
        string CodecName,
        int SampleRate,
        int Channels,
        int Interleave)
    {
        public double? DurationSeconds { get; init; }
    }
}
