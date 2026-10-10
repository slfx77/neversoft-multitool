using System.IO.Compression;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Adapts the existing ZIP and DTRZ DeflateStream codec to Shared's exact-size owning snapshot.</summary>
internal static class DeflateEntrySnapshot
{
    /// <summary>Validates the complete decoded entry and opaque stored suffix before admitting a seekable cursor.</summary>
    /// <param name="borrowedStored">The readable exact stored range at its beginning; it remains caller-owned.</param>
    /// <param name="decodedLength">The existing declared decoded extent after backend size admission.</param>
    /// <param name="cancellationToken">Cancels bounded staging, padding reads and final admission.</param>
    /// <returns>An independent read-only cursor at zero; disposing it closes its private delete-on-close file.</returns>
    /// <exception cref="InvalidDataException">Deflate decoding fails, or decoded bytes are shorter or longer than declared.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the original caller token.</exception>
    /// <exception cref="IOException">Stored input or snapshot storage fails.</exception>
    /// <remarks>
    /// ZIP and DTRZ retain their existing ZIP size diagnostics and DeflateStream interpretation. Raw entries
    /// and public byte-array readers do not use this adapter. Stored and decoded entry-sized arrays are absent
    /// from this route, but decoded temporary disk remains proportional to the declared extent. The caller's
    /// source lease is borrowed during preparation; only the independent decoded snapshot transfers to the cursor.
    /// Cleanup failure is attached under Data["DeflateEntrySnapshot.InputCleanupFailure"] without replacing
    /// the original opening failure or cancellation token.
    /// </remarks>
    internal static Stream Open(Stream borrowedStored, long decodedLength,
        CancellationToken cancellationToken = default) =>
        ArchiveEntrySnapshot.Open(borrowedStored, decodedLength, "ZIP", "DeflateEntrySnapshot.InputCleanupFailure",
            static stored => new DeflateStream(stored, CompressionMode.Decompress, leaveOpen: true), cancellationToken);
}
