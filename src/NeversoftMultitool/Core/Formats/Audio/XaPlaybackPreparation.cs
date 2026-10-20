using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Prepares original XA bytes for native admission without creating a complete decoded waveform.</summary>
internal static class XaPlaybackPreparation
{
    /// <summary>Copies the selected channel's encoded sectors, or a raw parent's original sound groups.</summary>
    /// <param name="source">The borrowed source whose lease outlives preparation and any failed input retirement.</param>
    /// <param name="channelNumber">An exact child channel, or null for the existing sole-channel/channel-zero parent policy.</param>
    /// <param name="cancellationToken">Cancels admission and each bounded encoded read or write.</param>
    /// <returns>An independent encoded file owner, or null when no requested playable timeline exists.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    /// <exception cref="IOException">Input, preparation or resource retirement fails.</exception>
    /// <remarks>
    /// Run on a worker thread. The existing synchronous input owner must remain alive until the shared asynchronous
    /// file producer has drained. Source retirement markers remain on the original exception; a failed independent
    /// file deletion uses the existing AudioPlaybackPreparation retirement keys. Compressed OpenRead implementations
    /// may still buffer, and forward-only input requires the existing bounded-memory disk snapshot.
    /// </remarks>
    internal static PreparedMediaFile? Prepare(AssetSource source, int? channelNumber = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (channelNumber is < byte.MinValue or > byte.MaxValue)
        {
            return null;
        }

        PreparedMediaFile? prepared = null;
        try
        {
            var result = AudioSourceInput.Execute(source, input =>
            {
                var length = input.Length;
                var channels = XaStreamConverter.ReadChannels(input, length, cancellationToken);
                byte? selected = null;
                long expectedLength;
                if (channels is null)
                {
                    if (channelNumber.HasValue || length < XaDecoder.SoundGroupSize
                        || length % XaDecoder.SoundGroupSize != 0)
                    {
                        return null;
                    }
                    expectedLength = length;
                }
                else
                {
                    selected = 0;
                    if (channelNumber.HasValue)
                    {
                        selected = (byte)channelNumber.Value;
                    }
                    else if (channels.Count == 1)
                    {
                        selected = channels.Keys.First();
                    }
                    if (!channels.TryGetValue(selected.Value, out var description))
                    {
                        return null;
                    }
                    expectedLength = checked(description.Sectors * XaDecoder.SectorSize);
                }

                prepared = PreparedMediaFile.CreateAsync((output, token) =>
                {
                    CopyEncoded(input, output, length, selected, token);
                    return Task.CompletedTask;
                }, ".xa", expectedLength, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
                return prepared;
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception failure)
        {
            if (prepared is not null && AudioSourceInput.GetPreparedRetirement(failure) is not null)
            {
                // Execute has finished publishing all source markers; storage and source inputs must retire first.
                var inputs = AudioSourceInput.GetRetirement(failure)!;
                failure.Data[AudioPlaybackPreparation.RetirementDataKey] = new MediaInputOwner(inputs, prepared);
                failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
            }
            else if (prepared is not null)
            {
                // The producer is drained; this independent output no longer borrows the failed source cursor.
                try { prepared.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                catch (Exception cleanupFailure)
                {
                    failure.Data[AudioPlaybackPreparation.RetirementDataKey] = prepared;
                    failure.Data[AudioPlaybackPreparation.CleanupFailureDataKey] = cleanupFailure;
                    failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                }
            }
            throw;
        }
    }

    /// <summary>Copies exact source bytes with one sector-sized buffer and no PCM decoding.</summary>
    /// <param name="input">The borrowed admitted seekable source positioned independently by this method.</param>
    /// <param name="output">The shared producer's borrowed, length-limited destination.</param>
    /// <param name="length">The source extent captured during admission.</param>
    /// <param name="channel">The original channel byte, or null for raw sound groups.</param>
    /// <param name="cancellationToken">Cancels between bounded reads and writes.</param>
    /// <exception cref="IOException">An admitted source range or output cannot be read or written.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled.</exception>
    private static void CopyEncoded(Stream input, Stream output, long length, byte? channel,
        CancellationToken cancellationToken)
    {
        Span<byte> buffer = stackalloc byte[XaDecoder.SectorSize];
        input.Position = 0;
        for (long offset = 0; offset < length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, length - offset);
            input.ReadExactly(buffer[..count]);
            cancellationToken.ThrowIfCancellationRequested();
            if (!channel.HasValue || (buffer[1] == channel.Value && (buffer[2] & XaDecoder.SubmodeAudio) != 0))
            {
                output.Write(buffer[..count]);
            }
            offset += count;
        }
    }
}
