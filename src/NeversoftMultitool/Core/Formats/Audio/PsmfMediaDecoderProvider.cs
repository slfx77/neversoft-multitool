// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Composes original H.264 and private ATRAC audio through Shared's owning playback implementation.</summary>
/// <remarks>Windows admission precedes this application provider. Installed FFmpeg supplies codecs, while this
/// adapter supplies PSMF framing, occurrence identity and the original audio clock. No complete video transcode,
/// separate player, assumed codec delay, sample trim or player-level mute is introduced.</remarks>
internal sealed class PsmfMediaDecoderProvider : IMediaDecoderProvider
{
    private readonly Func<MediaDecoderInput, DecodedMediaKind, CancellationToken,
        ValueTask<IDecodedMediaDecoder?>> _openComponent;

    /// <summary>Uses an injected component factory or the existing optional installed FFmpeg implementation.</summary>
    /// <param name="openComponent">The borrowed-input component factory, without discovery or work at construction.</param>
    internal PsmfMediaDecoderProvider(Func<MediaDecoderInput, DecodedMediaKind, CancellationToken,
        ValueTask<IDecodedMediaDecoder?>>? openComponent = null)
    {
        var ffmpeg = new FfmpegDecoderProvider();
        _openComponent = openComponent ?? ffmpeg.TryOpenAsync;
    }

    /// <summary>The invariant application codec-provider identity.</summary>
    public string Id => "neversoft-psmf";

    /// <summary>Opens complete original components while retaining compressed preparation until decoder retirement.</summary>
    /// <param name="input">The immutable original input borrowed from the owning Shared provider chain.</param>
    /// <param name="cancellationToken">Cancels bounded demux, codec preparation and admission after child work drains.</param>
    /// <returns>A Shared owning decoder, or null after a completely retired unsupported source or missing codec.</returns>
    /// <exception cref="InvalidDataException">Recognized source framing, timestamps or prepared audio is malformed.</exception>
    /// <exception cref="IOException">Original input, component decoding or retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels the operation.</exception>
    // Exceptional cleanup reads every published owner; Sonar does not follow these catch-path ownership transitions.
#pragma warning disable S1854
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        var (inspection, clock) = await Task.Run(() => Inspect(input, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (inspection is null || PsmfPlaybackPolicy.GetRequirements(inspection) is null ||
            inspection.Audio is not null && clock is null)
        {
            return null;
        }

        IDecodedMediaDecoder? retained = null;
        IDecodedMediaDecoder? video = null;
        IAsyncDisposable? inputs = null;
        try
        {
            video = await _openComponent(input, DecodedMediaKind.Video, cancellationToken).ConfigureAwait(false);
            retained = video;
            cancellationToken.ThrowIfCancellationRequested();
            if (video is null)
            {
                return null;
            }
            if (!MatchesVideo(video, inspection.VideoStreamId!.Value))
            {
                var rejected = video;
                retained = null;
                await RetireRejectedAsync(rejected).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            if (inspection.Audio is null)
            {
                retained = null;
                return video;
            }

            clock = clock!.AlignEpoch(video.Description.TimelineOrigin, cancellationToken);
            if (clock is null)
            {
                var rejected = video;
                retained = null;
                await RetireRejectedAsync(rejected).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            var prepared = await Task.Run(() => Prepare(input, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (prepared is null)
            {
                throw new InvalidDataException("The PSMF soundtrack disappeared before decoder preparation.");
            }
            inputs = prepared;
            retained = new OwnedMediaDecoder(video, inputs);
            if (prepared.Metadata != inspection.Audio)
            {
                throw new InvalidDataException("The PSMF soundtrack changed before decoder preparation.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            var audioInput = new MediaDecoderInput(prepared.PreparedPath, Path.GetFileName(prepared.PreparedPath),
                input.AssetReference);
            var audio = await _openComponent(audioInput, DecodedMediaKind.Audio, cancellationToken).ConfigureAwait(false);
            if (audio is not null)
            {
                inputs = new MediaInputOwner(audio, prepared);
                retained = new OwnedMediaDecoder(video, inputs);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (audio is null || !MatchesAudio(audio, inspection.Audio))
            {
                var rejected = retained;
                retained = null;
                inputs = null;
                await RetireRejectedAsync(rejected).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            var nativeId = string.Create(CultureInfo.InvariantCulture, $"0x{inspection.Audio.PrivateStreamId:X2}");
            var track = new DecodedMediaTrack($"psmf-private:{nativeId}", DecodedMediaKind.Audio, "atrac3p", true,
                NativeId: nativeId, Revision: "PSMF:0012", Platform: "PSP",
                VerifiedCoverage: ["Private ATRAC3+; source AU PTS; complete-prefix replay; no inferred trim"],
                Audio: new DecodedAudioFormat(inspection.Audio.SampleRate, inspection.Audio.Channels));
            var mapped = new PsmfAudioDecoder(audio, clock, track, prepared);
            inputs = mapped;
            retained = new OwnedMediaDecoder(video, inputs);
            var combined = new CombinedDecodedMediaDecoder(video, mapped);
            retained = combined;
            cancellationToken.ThrowIfCancellationRequested();
            retained = null;
            return combined;
        }
        catch (Exception failure)
        {
            var partial = failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] as IDecodedMediaDecoder;
            var stage = failure.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
            if (partial is not null || stage is not null)
            {
                // A child has already failed retirement. Preserve its next explicit retry rather than retrying now.
                if (retained is not null)
                {
                    failure.Data.Remove(IMediaDecoderProvider.PartialDecoderDataKey);
                    failure.Data.Remove(StreamingMediaProcess.RetirementDataKey);
                    IAsyncDisposable pending = stage!;
                    if (partial is not null)
                    {
                        pending = stage is null || ReferenceEquals(stage, partial)
                            ? partial : new MediaInputOwner(partial, stage);
                    }
                    retained = new OwnedMediaDecoder(video!, inputs is null
                        ? pending : new MediaInputOwner(pending, inputs));
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = retained;
                }
            }
            else if (retained is not null)
            {
                try
                {
                    await retained.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = retained;
                    failure.Data["PsmfMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }
#pragma warning restore S1854

    /// <summary>Uses original signatures and the existing complete packet walk before consulting any codec.</summary>
    /// <param name="input">The borrowed immutable source path; its extension is not format evidence.</param>
    /// <param name="cancellationToken">Cancels source inspection and qualified source-clock preparation.</param>
    /// <returns>The original supported inventory and optional audio clock, or no inventory for unrelated bytes.</returns>
    private static (PsmfPlaybackInspection? Inspection, PsmfAudioClock? Clock) Inspect(MediaDecoderInput input,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(input.PreparedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> signature = stackalloc byte[4];
        var count = source.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
        if (count != signature.Length || !signature.SequenceEqual("PSMF"u8))
        {
            return (null, null);
        }
        var inspection = PsmfAudioExtractor.InspectForPlayback(source, cancellationToken);
        if (PsmfPlaybackPolicy.GetRequirements(inspection) is null)
        {
            return (inspection, null);
        }
        var clock = inspection.Audio is { } audio
            ? PsmfAudioClock.TryRead(source, audio, cancellationToken) : null;
        cancellationToken.ThrowIfCancellationRequested();
        return (inspection, clock);
    }

    /// <summary>Prepares compressed audio without retaining an unused source cursor or materializing decoded PCM.</summary>
    /// <param name="input">The original immutable input retained by the outer owning chain.</param>
    /// <param name="cancellationToken">Cancels both bounded validation and copy passes.</param>
    /// <returns>The exact owning private OMA input, or null if the input is now silent.</returns>
    private static PsmfPreparedAudio? Prepare(MediaDecoderInput input, CancellationToken cancellationToken)
    {
        using var source = new FileStream(input.PreparedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        return PsmfAudioExtractor.PrepareAudio(source, Path.GetTempPath(), cancellationToken);
    }

    /// <summary>Requires the selected decoded H.264 occurrence to match the sole original video identity.</summary>
    /// <param name="video">The still-owned component returned by the codec factory.</param>
    /// <param name="streamId">The original E0–EF MPEG video identifier.</param>
    /// <returns>Whether codec, geometry, original identity and initial selection all agree.</returns>
    private static bool MatchesVideo(IDecodedMediaDecoder video, byte streamId)
    {
        if (video.Description.Tracks.Count != 1 || video.Selection.AudioTrackId is not null)
        {
            return false;
        }
        var track = video.Description.Tracks[0];
        return track.Id == video.Selection.VideoTrackId && track.Kind == DecodedMediaKind.Video && track.IsSupported &&
               track.Codec == "h264" && track.Video is not null && track.Audio is null &&
               track.NativeId == string.Create(CultureInfo.InvariantCulture, $"0x{0x100 + streamId:x}");
    }

    /// <summary>Checks the actual sole ATRAC decoder before transferring compressed input ownership to its adapter.</summary>
    /// <param name="audio">The still-owned decoded OMA component.</param>
    /// <param name="metadata">The original selected frame format.</param>
    /// <returns>Whether codec, selected occurrence and PCM format match the original soundtrack.</returns>
    private static bool MatchesAudio(IDecodedMediaDecoder audio, PsmfAudioProbeResult metadata)
    {
        if (audio.Description.Tracks.Count != 1 || audio.Selection.VideoTrackId is not null)
        {
            return false;
        }
        var track = audio.Description.Tracks[0];
        return track.Id == audio.Selection.AudioTrackId && track.Kind == DecodedMediaKind.Audio && track.IsSupported &&
               track.Codec == "atrac3p" && track.Video is null && track.Audio is { } format &&
               format.SampleRate == metadata.SampleRate && format.Channels == metadata.Channels;
    }

    /// <summary>Retires a cleanly rejected decoder once, publishing any failed drain for the owning chain's retry.</summary>
    /// <param name="rejected">The latest complete decoder/input owner.</param>
    /// <returns>Completion only after every dependency has retired.</returns>
    private static async ValueTask RetireRejectedAsync(IDecodedMediaDecoder rejected)
    {
        try
        {
            await rejected.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = rejected;
            throw;
        }
    }
}
