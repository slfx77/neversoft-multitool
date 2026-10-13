using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Admits original VID1 bytes to the existing game codec and its portable decode-ahead owner.</summary>
/// <remarks>Compressed video uses indexed reads over a retained source handle. First-track audio streams through
/// Shared's process and bounded PCM owners; readiness stages one frame and retirement drains the producer before input.
/// One options snapshot is reused by every open through this provider, including independent analysis reopens.</remarks>
internal sealed class Vid1MediaDecoderProvider : IMediaDecoderProvider
{
    private static readonly string[] AudioIdentityLibraries =
        ["libavutil", "libavcodec", "libavformat", "libavfilter", "libswresample"];
    private readonly Vid1DecoderOptions _options;

    /// <summary>Captures the existing effective diagnostic settings once without starting a decoder or discovering tools.</summary>
    /// <param name="options">A supplied fixed snapshot, or the current effective settings.</param>
    internal Vid1MediaDecoderProvider(Vid1DecoderOptions? options = null) => _options = options ?? Vid1DecoderOptions.Capture();

    /// <summary>The invariant provider registration identity.</summary>
    public string Id => "neversoft-vid1";

    /// <summary>Recognizes the VID1 marker, preserves the original basename variant and warms the bounded video queue.</summary>
    /// <param name="input">Caller-retained immutable prepared file, original basename and optional exact occurrence.</param>
    /// <param name="cancellationToken">Cancels file reads, audio preparation or preroll and drains owned work.</param>
    /// <returns>An owning warmed decoder, or null only for unrecognized bytes.</returns>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        IAsyncDisposable? retained = null;
        Vid1DecodedMediaDecoder? decoder = null;
        try
        {
            var stream = new FileStream(input.PreparedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            retained = stream;
            var marker = new byte[4];
            if (stream.Length < marker.Length)
            {
                await retained.DisposeAsync().ConfigureAwait(false);
                retained = null;
                return null;
            }
            await stream.ReadExactlyAsync(marker, cancellationToken).ConfigureAwait(false);
            if (!marker.AsSpan().SequenceEqual("VID1"u8))
            {
                await retained.DisposeAsync().ConfigureAwait(false);
                retained = null;
                return null;
            }
            var videoCursor = new ReadOnlyFileRangeStream(stream.SafeFileHandle, 0, stream.Length);
            retained = new MediaInputOwner(videoCursor, stream);
            var sourceOwner = (MediaInputOwner)retained;
            var prepared = await Task.Run(() => CreateAsync(input, videoCursor, stream, sourceOwner,
                cancellationToken), cancellationToken).ConfigureAwait(false);
            decoder = prepared.Decoder;
            retained = decoder;
            if (prepared.Audio is { } audio)
            {
                await audio.PrepareAsync(token => Vid1AudioExtractor.OpenPcm16StreamAsync(
                    stream, prepared.AudioTrack!, prepared.Ffmpeg!, sourceOwner, token), cancellationToken).ConfigureAwait(false);
            }
            await decoder.PrimeAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return decoder;
        }
        catch (Exception failure)
        {
            if (retained is not null)
            {
                try
                {
                    await retained.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    if (decoder is not null)
                    {
                        failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = decoder;
                    }
                    failure.Data["Vid1MediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Captures metadata and establishes complete retirement ownership before audio streaming starts a process.</summary>
    /// <param name="input">The original filename context and retained prepared path.</param>
    /// <param name="videoCursor">Independent positional-read cursor over the same protected file handle.</param>
    /// <param name="audioCursor">Original file cursor used for metadata and first-track streaming, independent of video reads.</param>
    /// <param name="sourceOwner">The protected read handle borrowed for metadata and transferred after construction succeeds.</param>
    /// <param name="cancellationToken">Cancels metadata scanning and executable discovery.</param>
    /// <returns>The owning decoder, optional unprepared audio source, executable and retained first-track metadata.
    /// Complete audio validation precedes process creation; its unchanged headers are reused over the same protected cursor.</returns>
    private async Task<(Vid1DecodedMediaDecoder Decoder, Vid1PreparedAudio? Audio, string? Ffmpeg,
        Vid1AudioExtractor.Vid1AudioTrack? AudioTrack)> CreateAsync(
        MediaDecoderInput input, Stream videoCursor, FileStream audioCursor, IAsyncDisposable sourceOwner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var video = Vid1VideoStream.Open(videoCursor, input.OriginalFileName, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<Vid1AudioExtractor.Vid1AudioTrack> audioTracks = [];
        var audioError = string.Empty;
        if (video.HasAudio &&
            !Vid1AudioExtractor.TryReadTrackMetadata(audioCursor, out audioTracks, out audioError, cancellationToken))
        {
            throw new InvalidDataException(audioError);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Vid1PreparedAudio? audio = null;
        string? ffmpeg = null;
        var unavailable = new List<DecodedMediaTrack>();
        if (audioTracks.Count > 0)
        {
            ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
            foreach (var trackIndex in audioTracks.Select(static track => track.TrackIndex))
            {
                if (trackIndex == 0 && ffmpeg is not null)
                {
                    continue;
                }
                unavailable.Add(new DecodedMediaTrack($"audio:{trackIndex}", DecodedMediaKind.Audio, "vorbis", false,
                    UnsupportedReason: ffmpeg is not null ? "Legacy VID1 playback decodes only its first audio track."
                        : "The existing VID1 Vorbis decoder requires an available FFmpeg executable.",
                    NativeIndex: trackIndex));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (ffmpeg is not null)
        {
            var first = audioTracks[0];
            // Capture before the first PCM process; replay keeps this identity rather than adopting a changed binary.
            var fingerprint = new FfmpegDecoderFingerprint(ffmpeg, Vid1PreparedAudio.DecoderRecipe,
                AudioIdentityLibraries);
            audio = new Vid1PreparedAudio(first.SampleRate, first.Channels, fingerprint.ReadAsync);
        }
        try
        {
            return (new Vid1DecodedMediaDecoder(video, audio, unavailable, sourceOwner, _options), audio, ffmpeg,
                audio is null ? null : audioTracks[0]);
        }
        catch
        {
            if (audio is not null)
            {
                await audio.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }
}
