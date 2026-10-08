using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Admits original VID1 bytes to the existing game codec and its portable decode-ahead owner.</summary>
/// <remarks>Compressed video retains its original materialized representation. First-track audio is prepared on disk
/// and read through Shared's bounded PCM cursor; cancellation drains preparation before source retirement.
/// One options snapshot is reused by every open through this provider, including independent analysis reopens.</remarks>
internal sealed class Vid1MediaDecoderProvider : IMediaDecoderProvider
{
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
            if (stream.Length > Array.MaxLength)
            {
                throw new NotSupportedException("VID1 input exceeds the existing whole-file parser's addressable array.");
            }
            var data = new byte[(int)stream.Length];
            stream.Position = 0;
            await stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            var prepared = await Task.Run(() => CreateAsync(input, data, stream, cancellationToken), cancellationToken).ConfigureAwait(false);
            decoder = prepared.Decoder;
            retained = decoder;
            if (prepared.Audio is { } audio)
            {
                await audio.PrepareAsync((oggPath, pcmPath, token) => Vid1AudioExtractor.PreparePcm16Async(
                    stream, 0, prepared.Ffmpeg!, oggPath, pcmPath, token), cancellationToken).ConfigureAwait(false);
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

    /// <summary>Captures metadata and establishes complete retirement ownership before audio preparation creates files.</summary>
    /// <param name="input">The original filename context and retained prepared path.</param>
    /// <param name="data">One captured complete VID1 input.</param>
    /// <param name="sourceOwner">The protected read handle borrowed for metadata and transferred after construction succeeds.</param>
    /// <param name="cancellationToken">Cancels metadata scanning and executable discovery.</param>
    /// <returns>The owning decoder and optional unprepared audio source with its resolved decoder executable.</returns>
    private async Task<(Vid1DecodedMediaDecoder Decoder, Vid1PreparedAudio? Audio, string? Ffmpeg)> CreateAsync(
        MediaDecoderInput input, byte[] data, FileStream sourceOwner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Vid1VideoFile.TryParse(data, input.OriginalFileName, out var file, out var videoError))
        {
            throw new InvalidDataException(videoError);
        }
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<Vid1AudioExtractor.Vid1AudioProbeResult> audioTracks = [];
        var audioError = string.Empty;
        if (HasAudioHeader(data, cancellationToken) &&
            !Vid1AudioExtractor.TryProbeTracks(sourceOwner, out audioTracks, out audioError, cancellationToken))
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
            audio = new Vid1PreparedAudio(first.SampleRate, first.Channels);
        }
        try
        {
            return (new Vid1DecodedMediaDecoder(file!, audio, unavailable, sourceOwner, _options), audio, ffmpeg);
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

    /// <summary>Distinguishes an absent soundtrack from a malformed present AUDH without interpreting extractor diagnostics.</summary>
    /// <param name="data">Bytes already admitted by the existing complete video parser.</param>
    /// <param name="cancellationToken">Cancels bounded HEAD-child scanning.</param>
    /// <returns>Whether an actual extent-checked AUDH child is present.</returns>
    private static bool HasAudioHeader(byte[] data, CancellationToken cancellationToken)
    {
        var head = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)));
        var end = checked(head + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(head + 4)));
        var offset = checked(head + 12);
        while (offset < end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = data.AsSpan(offset, end - offset);
            if (remaining.IndexOfAnyExcept((byte)0) < 0)
            {
                return false;
            }
            if (remaining.Length < 8)
            {
                throw new InvalidDataException("VID1 HEAD child header is truncated.");
            }
            var size = BinaryPrimitives.ReadUInt32BigEndian(remaining[4..]);
            if (size < 8 || size > remaining.Length)
            {
                throw new InvalidDataException("VID1 HEAD child extends beyond its declared container.");
            }
            if (remaining[..4].SequenceEqual("AUDH"u8))
            {
                return true;
            }
            offset += (int)size;
        }
        return false;
    }
}
