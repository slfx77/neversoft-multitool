using System.Buffers;
using System.IO.Compression;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Prepares a seekable PKR cursor without retaining stored or decoded entry-sized arrays.</summary>
internal static class PkrEntrySnapshot
{
    private const int DrainBufferSize = 64 * 1024;

    /// <summary>Fully validates the decoded extent and remaining stored bytes before returning an owning cursor.</summary>
    /// <param name="borrowedStored">The readable stored-entry range at its beginning; it remains caller-owned.</param>
    /// <param name="decodedLength">The declared decoded extent, after the filesystem's existing integer limits.</param>
    /// <param name="cancellationToken">Cancellation observed during staging, padding reads, and final admission.</param>
    /// <returns>A read-only, seekable snapshot at zero; disposal retires its private delete-on-close file.</returns>
    /// <exception cref="InvalidDataException">The zlib payload is invalid or its decoded size differs from the declaration.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled; the original token is preserved.</exception>
    /// <exception cref="IOException">Stored input or temporary-file I/O fails.</exception>
    /// <remarks>The codec is the existing ZLibStream. Trailing encoded padding remains opaque and allowed, but is drained
    /// before admission. Working memory consists of fixed codec state and bounded 64 KiB copy/drain buffers; decoded
    /// storage is a private temporary file. Failure never closes the borrowed stored input. An independent snapshot
    /// retirement failure is attached to the opening exception under Data["PkrEntrySnapshot.InputCleanupFailure"].</remarks>
    internal static Stream Open(Stream borrowedStored, long decodedLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(borrowedStored);
        cancellationToken.ThrowIfCancellationRequested();
        if (decodedLength < 0)
        {
            // The existing decoded-array allocation rejects a negative declared extent with this exception type.
            throw new OverflowException();
        }

        SeekableInputSnapshot? snapshot = null;
        try
        {
            using (var zlib = new ZLibStream(borrowedStored, CompressionMode.Decompress, leaveOpen: true))
            using (var decoded = new DeclaredPkrEntryStream(zlib, decodedLength))
            {
                snapshot = SeekableInputSnapshot.Create(decoded, decodedLength, cancellationToken);
            }

            DrainStoredPadding(borrowedStored, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new SnapshotArchiveEntryStream(snapshot);
        }
        catch (Exception failure)
        {
            try
            {
                snapshot?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                // Retain the opening failure/token if private temporary retirement independently fails.
                failure.Data["PkrEntrySnapshot.InputCleanupFailure"] = cleanupFailure;
            }

            throw;
        }
    }

    /// <summary>Consumes any stored suffix without interpreting padding or allocating a stored-entry array.</summary>
    /// <param name="stored">The borrowed range advanced by the codec, including its read-ahead.</param>
    /// <param name="cancellationToken">Cancellation checked before and after each read and at EOF.</param>
    private static void DrainStoredPadding(Stream stored, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(DrainBufferSize);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stored.Read(buffer.AsSpan(0, DrainBufferSize));
                cancellationToken.ThrowIfCancellationRequested();
                if ((uint)read > DrainBufferSize)
                {
                    throw new IOException("The stored PKR input returned an invalid read count.");
                }

                if (read == 0)
                {
                    return;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
