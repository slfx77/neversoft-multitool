using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Admits original VID1 bytes to the existing game codec and its portable decode-ahead owner.</summary>
/// <remarks>Compressed video uses indexed reads over a retained source handle. Selected-track audio streams through
/// Shared's process and bounded PCM owners; readiness stages one frame and retirement drains the producer before input.
/// One options snapshot is reused by every open through this provider, including independent analysis reopens.</remarks>
internal sealed class Vid1MediaDecoderProvider : IMediaDecoderProvider
{
    private static readonly string[] AudioIdentityLibraries =
        ["libavutil", "libavcodec", "libavformat", "libavfilter", "libswresample"];
    private readonly Vid1DecoderOptions _options;
    private readonly Func<string, FileStream> _open;

    /// <summary>Captures the existing effective diagnostic settings once without starting a decoder or discovering tools.</summary>
    /// <param name="options">A supplied fixed snapshot, or the current effective settings.</param>
    internal Vid1MediaDecoderProvider(Vid1DecoderOptions? options = null) : this(options, static path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan)) { }

    /// <summary>Captures fixed options and an independent real-file opener for deterministic read/retirement checks.</summary>
    /// <param name="options">The same supplied or effective diagnostic settings as the ordinary constructor.</param>
    /// <param name="open">Creates a protected file stream whose real handle supports the existing positional video cursor.</param>
    internal Vid1MediaDecoderProvider(Vid1DecoderOptions? options, Func<string, FileStream> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        _options = options ?? Vid1DecoderOptions.Capture();
        _open = open;
    }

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
            var stream = _open(input.PreparedPath);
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
            decoder = await Task.Run(() => CreateAsync(input, videoCursor, stream, sourceOwner,
                cancellationToken), cancellationToken).ConfigureAwait(false);
            retained = decoder;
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
                    // A failed file/range owner can exist before decoder construction succeeds.
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = retained;
                    failure.Data["Vid1MediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Captures all track metadata and transfers retirement ownership before any PCM process is prepared.</summary>
    /// <param name="input">Original filename and variant context.</param>
    /// <param name="videoCursor">Independent positional video cursor over the protected file handle.</param>
    /// <param name="audioCursor">The borrowed metadata/remux cursor, used by only one audio process at a time.</param>
    /// <param name="sourceOwner">Protected input prerequisites retired after video and audio.</param>
    /// <param name="cancellationToken">Cancels scans and executable discovery.</param>
    /// <returns>An owning decoder whose default audio is prepared lazily by its existing readiness call.</returns>
    private async Task<Vid1DecodedMediaDecoder> CreateAsync(MediaDecoderInput input, Stream videoCursor,
        FileStream audioCursor, MediaInputOwner sourceOwner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var video = Vid1VideoStream.Open(videoCursor, input.OriginalFileName, cancellationToken);
        IReadOnlyList<Vid1AudioExtractor.Vid1AudioTrack> audioTracks = [];
        if (video.HasAudio &&
            !Vid1AudioExtractor.TryReadTrackMetadata(audioCursor, out audioTracks, out var audioError, cancellationToken))
        {
            throw new InvalidDataException(audioError);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = audioTracks.Count == 0 ? null : SfdConverter.FindFfmpeg(cancellationToken);
        if (ffmpeg is null)
        {
            var unavailable = audioTracks.Select(static track => new DecodedMediaTrack($"audio:{track.TrackIndex}",
                DecodedMediaKind.Audio, "vorbis", false,
                UnsupportedReason: "The existing VID1 Vorbis decoder requires an available FFmpeg executable.",
                NativeIndex: track.TrackIndex)).ToArray();
            return new Vid1DecodedMediaDecoder(video, unsupportedAudioTracks: unavailable,
                inputOwner: sourceOwner, options: _options);
        }
        // One fixed executable identity is reused across track changes and independent analysis reopens.
        var fingerprint = new FfmpegDecoderFingerprint(ffmpeg, Vid1PreparedAudio.DecoderRecipe, AudioIdentityLibraries);
        var lookup = audioTracks.ToDictionary(static track => $"audio:{track.TrackIndex}", StringComparer.Ordinal);
        var supported = audioTracks.Select(static track => new DecodedMediaTrack($"audio:{track.TrackIndex}",
            DecodedMediaKind.Audio, "vorbis", true, NativeIndex: track.TrackIndex,
            Audio: new DecodedAudioFormat(track.SampleRate, track.Channels))).ToArray();
        var owner = new Vid1AudioTrackOwner(supported.Select(static track => track.Id).ToArray(),
            (id, token) => PrepareAudioAsync(audioCursor, lookup[id], ffmpeg, sourceOwner, fingerprint.ReadAsync, token));
        try
        {
            return new Vid1DecodedMediaDecoder(video, owner, supported, sourceOwner, _options);
        }
        catch (Exception failure)
        {
            try { await owner.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                failure.Data["Vid1MediaDecoderProvider.AudioCleanupFailure"] = cleanup;
            }
            throw;
        }
    }

    /// <summary>Prepares one soundtrack and retains its entire owning source if failed cleanup requires a retry.</summary>
    /// <param name="input">Borrowed exclusive remux cursor protected by sourceOwner.</param>
    /// <param name="track">The exact selected occurrence and original validated Vorbis headers.</param>
    /// <param name="ffmpeg">The existing resolved PCM decoder executable.</param>
    /// <param name="sourceOwner">Provides one process lease until producer and decoder drain.</param>
    /// <param name="identity">Reader for the previously captured executable and dependency identity.</param>
    /// <param name="cancellationToken">Cancels readiness and owned process work.</param>
    /// <returns>The ready frame-zero source; the lazy owner accepts it only after cancellation checks.</returns>
    private static async Task<ISeekableAudioSource> PrepareAudioAsync(Stream input,
        Vid1AudioExtractor.Vid1AudioTrack track, string ffmpeg, MediaInputOwner sourceOwner,
        Func<CancellationToken, ValueTask<byte[]?>> identity, CancellationToken cancellationToken)
    {
        var audio = new Vid1PreparedAudio(track.SampleRate, track.Channels, identity, track.TrackIndex);
        try
        {
            await audio.PrepareAsync(token => Vid1AudioExtractor.OpenPcm16StreamAsync(
                input, track, ffmpeg, sourceOwner, token), cancellationToken).ConfigureAwait(false);
            return audio;
        }
        catch (Exception failure)
        {
            try { await audio.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = audio;
                failure.Data["Vid1MediaDecoderProvider.AudioCleanupFailure"] = cleanup;
            }
            throw;
        }
    }
}
