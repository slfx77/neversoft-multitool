using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Stages original encoded audio for native playback without decoding or changing its source identity.</summary>
internal static class AudioPlaybackPreparation
{
    /// <summary>Exception data containing an asynchronous cleanup owner that the caller must retain and retry.</summary>
    internal const string RetirementDataKey = "NeversoftMultitool.AudioPlaybackPreparation.Retirement";

    /// <summary>Exception data containing a secondary cleanup failure without replacing the preparation failure.</summary>
    internal const string CleanupFailureDataKey = "NeversoftMultitool.AudioPlaybackPreparation.CleanupFailure";

    /// <summary>Exception data identifying an unadopted prepared file retained behind failed source cleanup.</summary>
    internal const string PreparedFilePathDataKey = "NeversoftMultitool.AudioPlaybackPreparation.PreparedFilePath";

    /// <summary>Tests the detected format label, keeping game containers and synthesized audio on their existing adapters.</summary>
    /// <param name="format">The content-aware format label already selected by the audio browser.</param>
    /// <returns>True for encoded streams that can attempt native playback before a registered codec fallback.</returns>
    /// <remarks>AT3 is the ATRAC3/ATRAC3plus label; PCM identifies the application's Xbox ADPCM format.
    /// VID remains excluded even when its filename ends in .ogg.</remarks>
    internal static bool IsNativeCandidate(string format) => format is "WAV" or "WMA" or "MP3" or "AMR" or "OGG" or "AT3" or "PCM";

    /// <summary>Copies one exact encoded payload through a bounded buffer and retires its cursor before returning ownership.</summary>
    /// <param name="source">The borrowed original asset; its source lease must outlive this task and any failed cursor cleanup.</param>
    /// <param name="originalFileName">The original filename, used only to retain its extension for native format detection.</param>
    /// <param name="expectedLength">The exact payload size, checked through EOF without requiring a seekable stream.</param>
    /// <param name="cancellationToken">Cancels opening and staging, and prevents adoption of a completed obsolete file.</param>
    /// <returns>An independently owned immutable file. The caller assumes file ownership only after successful return.</returns>
    /// <exception cref="ArgumentException">The source, filename, extension or length is invalid.</exception>
    /// <exception cref="EndOfStreamException">The input ends before its declared length.</exception>
    /// <exception cref="InvalidDataException">The input exceeds its declared length.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled before ownership transfers.</exception>
    /// <exception cref="IOException">Reading, staging or cursor retirement fails.</exception>
    /// <remarks>
    ///     This method owns only its cursor and prepared output, never the borrowed asset or archive. On cleanup failure,
    ///     the original exception carries <see cref="RetirementDataKey"/>; retain that owner ahead of the existing source
    ///     lease and retry disposal before releasing the lease. Failed Shared preparation storage precedes the cursor;
    ///     declared unfinished cleanup is never retried by this catch. Compressed sources may still buffer within OpenRead.
    /// </remarks>
    internal static async Task<PreparedMediaFile> PrepareAsync(AssetSource source, string originalFileName,
        long expectedLength, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedLength);
        cancellationToken.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(originalFileName);
        if (extension.Length == 0)
        {
            extension = ".bin";
        }

        var stream = source.OpenRead(cancellationToken);
        var inputOwner = new MediaInputOwner(stream);
        PreparedMediaFile? prepared = null;
        var retiringInput = false;
        var inputRetired = false;
        try
        {
            prepared = await PreparedMediaFile.CreateAsync(stream, extension, expectedLength,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            retiringInput = true;
            await inputOwner.DisposeAsync().ConfigureAwait(false);
            inputRetired = true;
            cancellationToken.ThrowIfCancellationRequested();
            return prepared;
        }
        catch (Exception failure)
        {
            var retirement = prepared is null ? inputOwner : new MediaInputOwner(inputOwner, prepared);
            var pendingPreparation = PreparedMediaFile.GetInputRetirement(failure);
            if (pendingPreparation is not null)
            {
                // Creation already failed cleanup; retain its exact storage before this cursor without retrying it.
                failure.Data[RetirementDataKey] = new MediaInputOwner(pendingPreparation, retirement);
                if (prepared is not null)
                {
                    failure.Data[PreparedFilePathDataKey] = prepared.FilePath;
                }
            }
            else if (retiringInput && !inputRetired)
            {
                // Cursor retirement already failed once; preserve the file and its dependency order for an explicit retry.
                failure.Data[RetirementDataKey] = retirement;
                failure.Data[PreparedFilePathDataKey] = prepared!.FilePath;
            }
            else
            {
                try
                {
                    await retirement.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[RetirementDataKey] = retirement;
                    failure.Data[CleanupFailureDataKey] = cleanupFailure;
                    if (prepared is not null)
                    {
                        failure.Data[PreparedFilePathDataKey] = prepared.FilePath;
                    }
                }
            }
            throw;
        }
    }
}
