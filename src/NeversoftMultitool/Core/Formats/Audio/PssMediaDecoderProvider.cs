// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Combines admitted MPEG video with the source engine's qualified bounded ADS PCM interpretation.</summary>
internal sealed class PssMediaDecoderProvider : IMediaDecoderProvider
{
    private readonly Func<MediaDecoderInput, DecodedMediaKind, CancellationToken, ValueTask<IDecodedMediaDecoder?>> _openVideo;

    /// <summary>Captures the existing optional FFmpeg component factory without opening inputs or discovering tools.</summary>
    /// <param name="openVideo">An injected component factory, or Shared's installed FFmpeg provider.</param>
    internal PssMediaDecoderProvider(
        Func<MediaDecoderInput, DecodedMediaKind, CancellationToken, ValueTask<IDecodedMediaDecoder?>>? openVideo = null)
    {
        var ffmpeg = new FfmpegDecoderProvider();
        _openVideo = openVideo ?? ffmpeg.TryOpenAsync;
    }

    /// <summary>The invariant source-specific provider identity.</summary>
    public string Id => "neversoft-pss";

    /// <summary>Retains original video and one selected ADS stage, producing PCM without transcoding the complete video.</summary>
    /// <param name="input">The immutable PSS input borrowed until the owning chain retires its decoder.</param>
    /// <param name="cancellationToken">Cancels probing, synchronous bounded preparation and first-frame readiness.</param>
    /// <returns>The existing owning session adapter, or null after a completely retired unsupported profile.</returns>
    /// <exception cref="InvalidDataException">Recognized packet, ADS or decoded sample data is malformed.</exception>
    /// <exception cref="IOException">Original input, private stage or retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled after child work drained.</exception>
    // Each assignment publishes the latest owner to exceptional cleanup; Sonar ignores these catch-path reads.
#pragma warning disable S1854
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!PssPlaybackPolicy.IsPss(input))
        {
            return null;
        }

        IDecodedMediaDecoder? retained = null;
        IDecodedMediaDecoder? video = null;
        IAsyncDisposable? inputs = null;
        try
        {
            // A real video owner exists before any ADS or WAV stage can need partial-retirement projection.
            video = await _openVideo(input, DecodedMediaKind.Video, cancellationToken).ConfigureAwait(false);
            if (video is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            retained = video;
            cancellationToken.ThrowIfCancellationRequested();
            var source = new FileStream(input.PreparedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            inputs = source;
            retained = new OwnedMediaDecoder(video, inputs);
            var preparation = await Task.Run(() => PssAudioExtractor.PrepareForPlayback(source, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            inputs = new MediaInputOwner(preparation, source);
            retained = new OwnedMediaDecoder(video, inputs);
            cancellationToken.ThrowIfCancellationRequested();
            var requirements = PssPlaybackPolicy.GetRequirements(preparation.Inspection);
            if (requirements is null || !HasSelectedOriginalVideo(video, preparation.Inspection))
            {
                var rejected = retained;
                retained = null;
                await RetireRejectedAsync(rejected).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            var first = await video.ReadVideoAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (preparation.Inspection.State == PssPlaybackAudioState.Absent)
            {
                var emptyOrVideo = new PssDecodedMediaDecoder(retained, first);
                retained = emptyOrVideo;
                cancellationToken.ThrowIfCancellationRequested();
                retained = null;
                return emptyOrVideo;
            }
            if (first is null || first.Timestamp != video.Description.TimelineOrigin)
            {
                var rejected = retained;
                retained = null;
                await RetireRejectedAsync(rejected).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            var wave = await Task.Run(() => SeekableInputSnapshot.CreateGenerated(preparation.WriteWave,
                Array.MaxLength + 44L, cancellationToken), cancellationToken).ConfigureAwait(false);
            var waveOwner = new ExploreArchiveOwner(wave);
            inputs = new MediaInputOwner(waveOwner, preparation, source);
            retained = new OwnedMediaDecoder(video, inputs);
            var pcm = await PcmWaveReader.OpenAsync(wave.Stream, leaveOpen: true, cancellationToken)
                .ConfigureAwait(false);
            inputs = new MediaInputOwner(pcm, waveOwner, preparation, source);
            retained = new OwnedMediaDecoder(video, inputs);
            var audioMetadata = preparation.Inspection.Audio!;
            var audioTrack = new DecodedMediaTrack("pss-private:0xa0", DecodedMediaKind.Audio,
                PssPlaybackPolicy.EnginePcmCodec, true, NativeId: "0xa0", Revision: "ADS:0x00000001", Platform: "PS2",
                VerifiedCoverage: ["ADS PCM16; 48000 Hz; stereo; 512-byte interleave; engine co-start v1"],
                Audio: new DecodedAudioFormat(audioMetadata.SampleRate, audioMetadata.Channels));
            var audio = new PcmDecodedMediaDecoder(pcm, audioTrack, first.Timestamp);
            inputs = new MediaInputOwner(audio, waveOwner, preparation, source);
            retained = new OwnedMediaDecoder(video, inputs);
            var combined = new CombinedDecodedMediaDecoder(video, audio, waveOwner, preparation, source);
            retained = combined;
            var recipe = string.Create(CultureInfo.InvariantCulture,
                $"{PssPlaybackPolicy.EnginePcmCodec}|wav-sha256={wave.Sha256}|wav-bytes={wave.Length}|ads=1|rate={pcm.SampleRate}|channels={pcm.Channels}|interleave={audioMetadata.Interleave}|origin-ticks={first.Timestamp.Ticks}");
            var decoder = new PssDecodedMediaDecoder(combined, first, recipe);
            retained = decoder;
            cancellationToken.ThrowIfCancellationRequested();
            retained = null;
            return decoder;
        }
        catch (Exception failure)
        {
            if (retained is not null)
            {
                var upstream = TakeFailedStage(failure);
                if (upstream is not null && video is not null)
                {
                    retained = new OwnedMediaDecoder(video, inputs is null
                        ? upstream : new MediaInputOwner(upstream, inputs));
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = retained;
                }
                else
                {
                    try
                    {
                        await retained.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception cleanup)
                    {
                        failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = retained;
                        failure.Data["PssMediaDecoderProvider.CleanupFailure"] = cleanup;
                    }
                }
            }
            throw;
        }
    }

#pragma warning restore S1854

    /// <summary>Requires the actual selected MPEG occurrence instead of treating a bare label or first stream as identity.</summary>
    /// <param name="video">The admitted video-only component.</param>
    /// <param name="inspection">The original packet listing with its single E0–EF source identity.</param>
    /// <returns>Whether selected kind, codec, geometry and original stream identity agree.</returns>
    private static bool HasSelectedOriginalVideo(IDecodedMediaDecoder video, PssPlaybackAudioInspection inspection)
    {
        if (video.Description.Tracks.Count != 1 || video.Selection.AudioTrackId is not null ||
            inspection.FirstVideoStreamId is not { } streamId)
        {
            return false;
        }
        var selected = video.Description.Tracks[0];
        return selected.Id == video.Selection.VideoTrackId && selected.Kind == DecodedMediaKind.Video &&
               selected.IsSupported && selected.Video is not null && selected.Codec == "mpeg2video" &&
               selected.NativeId == PssPlaybackPolicy.VideoNativeId(streamId);
    }

    /// <summary>Retires a cleanly rejected real decoder once and exposes failed cleanup for an explicit owning-chain retry.</summary>
    /// <param name="rejected">The complete existing decoder and ordered input ownership.</param>
    /// <returns>Completion after rejection releases every retained prerequisite.</returns>
    private static async Task RetireRejectedAsync(IDecodedMediaDecoder rejected)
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

    /// <summary>Moves exact failed ADS/generated-WAV stages behind the actual video decoder without duplicate ownership markers.</summary>
    /// <param name="failure">The original preparation failure carrying an already failed stage retirement.</param>
    /// <returns>The exact existing ordered stage owner, or null when no partial retirement was published.</returns>
    private static IAsyncDisposable? TakeFailedStage(Exception failure)
    {
        var audioOwner = failure.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
        if (audioOwner is not null)
        {
            failure.Data.Remove(StreamingMediaProcess.RetirementDataKey);
        }
        const string snapshotKey = "SeekableInputSnapshot.InputRetirement";
        var rawSnapshotOwner = failure.Data[snapshotKey];
        IAsyncDisposable? snapshotOwner = rawSnapshotOwner switch
        {
            IDisposable synchronous => new ExploreArchiveOwner(synchronous),
            IAsyncDisposable asynchronous => asynchronous,
            _ => null
        };
        if (snapshotOwner is not null)
        {
            failure.Data.Remove(snapshotKey);
        }
        if (audioOwner is null)
        {
            return snapshotOwner;
        }
        return snapshotOwner is null || ReferenceEquals(audioOwner, rawSnapshotOwner)
            ? audioOwner : new MediaInputOwner(audioOwner, snapshotOwner);
    }
}
