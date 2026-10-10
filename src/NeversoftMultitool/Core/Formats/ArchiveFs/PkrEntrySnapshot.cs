using System.IO.Compression;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Prepares a seekable PKR cursor without retaining stored or decoded entry-sized arrays.</summary>
internal static class PkrEntrySnapshot
{
    /// <summary>Fully validates the decoded extent and remaining stored bytes before returning an owning cursor.</summary>
    /// <param name="borrowedStored">The readable stored-entry range at its beginning; it remains caller-owned.</param>
    /// <param name="decodedLength">The declared decoded extent, after the filesystem's existing integer limits.</param>
    /// <param name="cancellationToken">Cancellation observed during staging, padding reads, and final admission.</param>
    /// <returns>A read-only, seekable snapshot at zero; disposal retires its private delete-on-close file.</returns>
    /// <exception cref="InvalidDataException">The zlib payload is invalid or its decoded size differs from the declaration.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled; the original token is preserved.</exception>
    /// <exception cref="IOException">Stored input or temporary-file I/O fails.</exception>
    /// <remarks>The original ZLibStream, PKR size diagnostics and cleanup diagnostic key remain unchanged.
    /// Working memory is bounded codec/copy state; the decoded snapshot has the exact declared disk extent.
    /// Failure never closes the borrowed stored input. Independent snapshot retirement failure is retained
    /// under Data["PkrEntrySnapshot.InputCleanupFailure"].</remarks>
    internal static Stream Open(Stream borrowedStored, long decodedLength,
        CancellationToken cancellationToken = default) =>
        ArchiveEntrySnapshot.Open(borrowedStored, decodedLength, "PKR", "PkrEntrySnapshot.InputCleanupFailure",
            static stored => new ZLibStream(stored, CompressionMode.Decompress, leaveOpen: true), cancellationToken);
}
