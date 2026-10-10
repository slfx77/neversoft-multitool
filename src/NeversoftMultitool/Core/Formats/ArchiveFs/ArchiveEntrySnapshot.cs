using System.Buffers;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Shares exact-size staging and retirement while application adapters retain their existing archive codecs.</summary>
internal static class ArchiveEntrySnapshot
{
    private const int DrainBufferSize = 64 * 1024;

    /// <summary>Copies one validated decoder pass into Shared's bounded owning snapshot, then drains opaque stored padding.</summary>
    /// <param name="borrowedStored">The caller-owned stored range, advanced but never disposed here.</param>
    /// <param name="decodedLength">The original declared decoded length after the backend's integer-sized admission.</param>
    /// <param name="formatName">The existing exact-size diagnostic label.</param>
    /// <param name="cleanupFailureKey">The original adapter's key for an independent snapshot-retirement failure.</param>
    /// <param name="openDecoder">Creates the existing leave-open codec; this factory owns the returned codec only.</param>
    /// <param name="cancellationToken">Cancels bounded copying, padding reads and final cursor admission.</param>
    /// <returns>The existing read-only cursor with MemoryStream-compatible logical seeking and snapshot disposal.</returns>
    /// <exception cref="ArgumentNullException">A borrowed input, format label, cleanup key or codec factory is null.</exception>
    /// <exception cref="OverflowException">The declaration is negative, preserving the original decoded-array rejection.</exception>
    /// <exception cref="InvalidDataException">The codec rejects input or its output is not exactly the declaration.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed with the caller's original token.</exception>
    /// <exception cref="IOException">Stored input or private temporary-file I/O fails.</exception>
    /// <remarks>
    /// Shared owns the temporary file, bounded copy buffer and hash; this adapter owns only codec validation
    /// and diagnostics. A completed snapshot uses exactly decodedLength bytes of temporary disk and no stored
    /// or decoded entry-sized arrays. The codec's fixed state and at most one 64 KiB pooled copy/drain buffer
    /// remain live during preparation. The caller still owns archive/source leases and final cursor disposal.
    /// </remarks>
    internal static Stream Open(Stream borrowedStored, long decodedLength, string formatName,
        string cleanupFailureKey, Func<Stream, Stream> openDecoder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(borrowedStored);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(formatName);
        ArgumentNullException.ThrowIfNull(cleanupFailureKey);
        ArgumentNullException.ThrowIfNull(openDecoder);
        if (decodedLength < 0)
        {
            throw new OverflowException();
        }

        SeekableInputSnapshot? snapshot = null;
        try
        {
            using (var codec = openDecoder(borrowedStored))
            using (var decoded = new DeclaredArchiveEntryStream(codec, decodedLength, formatName))
            {
                snapshot = SeekableInputSnapshot.Create(decoded, decodedLength, cancellationToken);
            }

            DrainStoredPadding(borrowedStored, formatName, cancellationToken);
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
                failure.Data[cleanupFailureKey] = cleanupFailure;
            }
            throw;
        }
    }

    /// <summary>Consumes a stored suffix without interpreting padding or allocating a stored-entry array.</summary>
    /// <param name="stored">The borrowed range advanced by the codec, including read-ahead.</param>
    /// <param name="formatName">The original format label for invalid stream read counts.</param>
    /// <param name="cancellationToken">Cancellation checked before and after each bounded read and at EOF.</param>
    private static void DrainStoredPadding(Stream stored, string formatName, CancellationToken cancellationToken)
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
                    throw new IOException($"The stored {formatName} input returned an invalid read count.");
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
