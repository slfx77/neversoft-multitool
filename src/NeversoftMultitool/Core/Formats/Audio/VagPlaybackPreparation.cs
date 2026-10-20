using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Stages an eligible original VAGp stream without preparing a complete decoded WAV.</summary>
/// <remarks>Unsupported profiles retain the existing WAV adapter.
/// No duration, channel revision or engine behavior is inferred from this bounded header admission.</remarks>
internal static class VagPlaybackPreparation
{
    private const int CopyBufferSize = 65536;

    /// <summary>Admits one bounded header and copies the unchanged encoded stream through its original cursor.</summary>
    /// <param name="source">The borrowed original asset whose source lease outlives this task and failed cleanup.</param>
    /// <param name="originalFileName">The original display filename, validated without using its arbitrary suffix as a staging path.</param>
    /// <param name="expectedLength">The exact catalog extent, verified through EOF for an eligible encoded stream.</param>
    /// <param name="cancellationToken">Cancels opening, bounded reads and writes, and adoption after cursor retirement.</param>
    /// <returns>An independently owned encoded file, or null after clean cursor retirement for an unsupported profile.</returns>
    /// <exception cref="ArgumentNullException">The original asset is null.</exception>
    /// <exception cref="ArgumentException">The original display filename is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The catalog extent is negative.</exception>
    /// <exception cref="EndOfStreamException">The source ends before its required prefix or eligible catalog extent.</exception>
    /// <exception cref="InvalidDataException">A recognized header is truncated or an eligible source exceeds its extent.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled before ownership transfers.</exception>
    /// <exception cref="IOException">Source access, staging or cursor retirement fails.</exception>
    /// <exception cref="AggregateException">Staging and owned output cleanup both fail.</exception>
    /// <remarks>Call on a worker. Only one cursor is opened, never rewound or reopened for an admitted profile.
    /// The admitted private file uses .vag while its caller preserves the original decoder filename.
    /// The producer uses a 48-byte prefix and at most one 64 KiB copy buffer; compressed OpenRead implementations
    /// may still buffer internally. Failed cleanup uses the existing AudioPlaybackPreparation retirement keys;
    /// retain that owner ahead of the original source lease and explicitly retry disposal before releasing it.
    /// Failed Shared preparation storage precedes cursor cleanup without an immediate retry.</remarks>
    internal static async Task<PreparedMediaFile?> TryPrepareAsync(AssetSource source, string originalFileName,
        long expectedLength, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedLength);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        var inputOwner = new MediaInputOwner(input);
        PreparedMediaFile? prepared = null;
        var retiringInput = false;
        var inputRetired = false;
        try
        {
            var prefix = new byte[VagPlaybackProfile.HeaderSize];
            var prefixLength = (int)Math.Min(expectedLength, prefix.Length);
            await ReadPrefixAsync(input, prefix.AsMemory(0, prefixLength), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (VagPlaybackProfile.TryRead(prefix.AsSpan(0, prefixLength), expectedLength, out _))
            {
                prepared = await PreparedMediaFile.CreateAsync(
                    (output, token) => CopyEncodedAsync(input, prefix, output, expectedLength, token),
                    ".vag", expectedLength, cancellationToken).ConfigureAwait(false);
            }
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
                failure.Data[AudioPlaybackPreparation.RetirementDataKey] = new MediaInputOwner(pendingPreparation, retirement);
                if (prepared is not null)
                {
                    failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                }
            }
            else if (retiringInput && !inputRetired)
            {
                // Preserve the failed cursor and any prepared file for an explicit retry in dependency order.
                failure.Data[AudioPlaybackPreparation.RetirementDataKey] = retirement;
                if (prepared is not null)
                {
                    failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                }
            }
            else
            {
                try
                {
                    await retirement.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[AudioPlaybackPreparation.RetirementDataKey] = retirement;
                    failure.Data[AudioPlaybackPreparation.CleanupFailureDataKey] = cleanupFailure;
                    if (prepared is not null)
                    {
                        failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                    }
                }
            }
            throw;
        }
    }

    /// <summary>Fills only the bounded header, honoring forward-only and short-read sources without seeking.</summary>
    /// <param name="input">The single borrowed cursor positioned at the original payload start.</param>
    /// <param name="prefix">The required header extent, at most 48 bytes.</param>
    /// <param name="cancellationToken">Cancels before and during each original read.</param>
    /// <returns>Completion after the required bounded prefix has been read.</returns>
    /// <exception cref="EndOfStreamException">The original source ends before the required prefix.</exception>
    /// <exception cref="IOException">The original source cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static async Task ReadPrefixAsync(Stream input, Memory<byte> prefix, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < prefix.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = await input.ReadAsync(prefix[offset..], cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                throw new EndOfStreamException("The VAG source ended before its catalog header extent.");
            }
            offset += count;
        }
    }

    /// <summary>Writes the original header and bounded remainder, checking exact encoded extent and EOF.</summary>
    /// <param name="input">The same original cursor, already positioned immediately after its complete header.</param>
    /// <param name="prefix">The exact original 48 header bytes retained during admission.</param>
    /// <param name="output">The shared producer's borrowed length-limited output.</param>
    /// <param name="expectedLength">The exact catalog extent admitted by the shared VAG profile.</param>
    /// <param name="cancellationToken">Cancels each original read and staged write.</param>
    /// <returns>Completion only after all original bytes and the following EOF have been observed.</returns>
    /// <exception cref="EndOfStreamException">The source ends before its eligible catalog extent.</exception>
    /// <exception cref="InvalidDataException">The source exceeds its eligible catalog extent.</exception>
    /// <exception cref="IOException">Reading or staging fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static async Task CopyEncodedAsync(Stream input, ReadOnlyMemory<byte> prefix, Stream output,
        long expectedLength, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await output.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        var buffer = new byte[CopyBufferSize];
        var remaining = expectedLength - prefix.Length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requested = (int)Math.Min(remaining, buffer.Length);
            var count = await input.ReadAsync(buffer.AsMemory(0, requested), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                throw new EndOfStreamException("The VAG source ended before its catalog extent.");
            }
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            remaining -= count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var trailingCount = await input.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (trailingCount != 0)
        {
            throw new InvalidDataException("The VAG source exceeds its catalog extent.");
        }
    }
}
