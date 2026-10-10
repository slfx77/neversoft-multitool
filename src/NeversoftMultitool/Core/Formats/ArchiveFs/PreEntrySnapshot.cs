using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Preserves complete encoded-input admission before bounded PRE decoding into an owning snapshot.</summary>
internal static class PreEntrySnapshot
{
    /// <summary>Captures the entire stored range before decoding its stable bytes and admitting an independent cursor.</summary>
    /// <param name="borrowedStored">The caller-owned stored range, advanced through its complete extent and never disposed here.</param>
    /// <param name="storedLength">The original encoded byte count after the filesystem's existing integer-sized admission.</param>
    /// <param name="decodedLength">The declared decoded extent, checked only after encoded capture as in the original array path.</param>
    /// <param name="cancellationToken">Cancels bounded input capture, output writes, and final cursor admission.</param>
    /// <returns>The existing read-only seekable cursor at zero; its disposal retires only the decoded temporary file.</returns>
    /// <exception cref="EndOfStreamException">The encoded range ends before its declared extent, before LZSS parsing begins.</exception>
    /// <exception cref="OverflowException">The original integer-sized decoded extent overflows or is negative.</exception>
    /// <exception cref="InvalidDataException">The unchanged LZSS decoder cannot produce the declared output extent.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the caller's token.</exception>
    /// <exception cref="IOException">Input or private snapshot I/O fails.</exception>
    /// <remarks>
    /// Stored suffixes remain uninterpreted but are completely read before decoding, preserving input-I/O
    /// precedence and the former stored array's isolation from mutations after capture. This does not make
    /// concurrently changing input atomic during capture. Peak logical temporary disk is storedLength plus
    /// decodedLength; only the decoded file remains after admission. Working memory is one 64 KiB copy buffer
    /// during capture, then the unchanged LZSS input/output buffers and history, with fixed stream/hash state.
    /// The filesystem/source lease remains caller-owned. Public array reads and extraction are unchanged.
    /// Independent cleanup failures and retryable existing owners are retained under encoded/decoded Data keys.
    /// </remarks>
    internal static Stream Open(Stream borrowedStored, long storedLength, long decodedLength,
        CancellationToken cancellationToken = default)
    {
        SeekableInputSnapshot? encoded = null;
        SeekableInputSnapshot? decoded = null;
        try
        {
            encoded = SeekableInputSnapshot.Create(borrowedStored, storedLength, cancellationToken);
            if (encoded.Length != storedLength)
            {
                throw new EndOfStreamException("The stored PRE range ended before its declared extent.");
            }

            var outputLength = checked((int)decodedLength);
            if (outputLength < 0)
            {
                // The original decoded-array allocation rejects negatives only after the stored read.
                throw new OverflowException();
            }

            var encodedInput = encoded.Stream;
            decoded = SeekableInputSnapshot.CreateGenerated(
                (output, _) => LzssDecoder.DecodeTo(encodedInput, output, outputLength),
                outputLength, cancellationToken);
            encoded.Dispose();
            encoded = null;
            cancellationToken.ThrowIfCancellationRequested();
            var cursor = new SnapshotArchiveEntryStream(decoded);
            decoded = null;
            return cursor;
        }
        catch (Exception failure)
        {
            RetireFailedSnapshot(encoded, failure, "PreEntrySnapshot.Encoded");
            RetireFailedSnapshot(decoded, failure, "PreEntrySnapshot.Decoded");
            throw;
        }
    }

    /// <summary>Independently retires one existing snapshot without masking the primary preparation failure.</summary>
    /// <param name="snapshot">The pending encoded or decoded owner, or null if its ownership already ended.</param>
    /// <param name="failure">The original failure to propagate.</param>
    /// <param name="keyPrefix">The distinct encoded or decoded Data-key prefix.</param>
    private static void RetireFailedSnapshot(SeekableInputSnapshot? snapshot, Exception failure, string keyPrefix)
    {
        try
        {
            snapshot?.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            failure.Data[keyPrefix + "InputCleanupFailure"] = cleanupFailure;
            failure.Data[keyPrefix + "InputRetirement"] = snapshot;
        }
    }
}
