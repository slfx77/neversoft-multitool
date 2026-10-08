using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Admits original VID1 bytes to the existing game codec and its portable decode-ahead owner.</summary>
/// <remarks>Compressed video and first-track PCM remain materialized as in legacy playback. Opening and the legacy
/// audio helper run off the caller thread; cancellation waits for that synchronous helper to finish before returning.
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
    /// <param name="cancellationToken">Cancels file reads or preroll and waits for any synchronous audio work to drain.</param>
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
            decoder = await Task.Run(() => Create(input, data, stream, cancellationToken), cancellationToken).ConfigureAwait(false);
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

    /// <summary>Reuses both original parsers and first-track audio preparation without suppressing recognized failures.</summary>
    /// <param name="input">The original filename context and retained prepared path.</param>
    /// <param name="data">One captured complete VID1 input.</param>
    /// <param name="sourceOwner">The protected read handle transferred only after decoder construction succeeds.</param>
    /// <param name="cancellationToken">Checked around the legacy synchronous parser/audio operations.</param>
    private Vid1DecodedMediaDecoder Create(MediaDecoderInput input, byte[] data, IAsyncDisposable sourceOwner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Vid1VideoFile.TryParse(data, input.OriginalFileName, out var file, out var videoError))
        {
            throw new InvalidDataException(videoError);
        }
        cancellationToken.ThrowIfCancellationRequested();
        List<Vid1AudioExtractor.Vid1AudioTrack> audioTracks = [];
        var audioError = string.Empty;
        if (HasAudioHeader(data, cancellationToken) && !Vid1AudioExtractor.TryParseVid1(data, out audioTracks, out audioError))
        {
            throw new InvalidDataException(audioError);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Vid1AudioExtractor.Vid1PcmAudio? audio = null;
        var unavailable = new List<DecodedMediaTrack>();
        if (audioTracks.Count > 0)
        {
            var available = SfdConverter.FindFfmpeg(cancellationToken) is not null;
            if (available)
            {
                var decoded = Vid1AudioExtractor.TryDecodeToPcm16(input.PreparedPath, out audio, out audioError);
                cancellationToken.ThrowIfCancellationRequested();
                if (!decoded || audio is null || audio.Pcm16.Length == 0)
                {
                    throw new IOException($"VID1 audio preparation failed: {audioError}");
                }
            }
            foreach (var trackIndex in audioTracks.Select(static track => track.TrackIndex))
            {
                if (trackIndex == 0 && audio is not null)
                {
                    continue;
                }
                unavailable.Add(new DecodedMediaTrack($"audio:{trackIndex}", DecodedMediaKind.Audio, "vorbis", false,
                    UnsupportedReason: available ? "Legacy VID1 playback decodes only its first audio track."
                        : "The existing VID1 Vorbis decoder requires an available FFmpeg executable.",
                    NativeIndex: trackIndex));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new Vid1DecodedMediaDecoder(file!, audio, unavailable, sourceOwner, _options);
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
