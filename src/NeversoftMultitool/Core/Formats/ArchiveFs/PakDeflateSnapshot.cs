// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Prepares existing headerless PAK Deflate coordinates without retaining a complete decoded array.</summary>
internal static class PakDeflateSnapshot
{
    private const string RetirementPrefix = "PakDeflateSnapshot.Input";

    /// <summary>Decodes a borrowed wrapper into independent temporary storage and verifies every encoded tail byte.</summary>
    /// <param name="borrowed">The readable, seekable wrapper at its original starting position; it remains caller-owned.</param>
    /// <param name="cancellationToken">Cancels decoded staging, encoded tail verification and final admission.</param>
    /// <returns>A nonempty, read-only decoded snapshot at zero, or null for clean unsupported, invalid, empty or excessive output.</returns>
    /// <exception cref="ArgumentNullException">The borrowed input is null.</exception>
    /// <exception cref="ArgumentException">The borrowed input cannot read and seek.</exception>
    /// <exception cref="IOException">Original encoded input, private storage or snapshot retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled with the original caller token.</exception>
    /// <remarks>
    /// Preserves the existing raw DeflateStream interpretation, nonempty verdict, Array.MaxLength decoded limit
    /// and allowance for unused encoded suffixes. Tail verification uses a bounded range that restores the
    /// decoder's final physical input position after every read. Copy memory is bounded; temporary disk is
    /// proportional to accepted decoded bytes. The caller validates the decoded PAK table separately and owns
    /// the returned snapshot. Marked partial-file retirement is never converted into an unsupported verdict;
    /// failed later work retains the snapshot under the existing generic retirement marker before source release.
    /// </remarks>
    internal static SeekableInputSnapshot? TryCreate(Stream borrowed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(borrowed);
        if (!borrowed.CanRead || !borrowed.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(borrowed));
        }
        cancellationToken.ThrowIfCancellationRequested();

        SeekableInputSnapshot? snapshot = null;
        try
        {
            try
            {
                using var deflate = new DeflateStream(borrowed, CompressionMode.Decompress, leaveOpen: true);
                snapshot = SeekableInputSnapshot.Create(deflate, Array.MaxLength, cancellationToken);
            }
            catch (Exception failure) when (IsCleanRejection(failure))
            {
                if (snapshot is not null)
                {
                    var completed = snapshot;
                    snapshot = null;
                    AssetInputRetirement.RetireFailedAdmission(failure,
                        [new ExploreArchiveOwner(completed)], RetirementPrefix + ".Rejected");
                    if (!IsCleanRejection(failure))
                    {
                        throw;
                    }
                }
                // Even a rejected wrapper retains the original complete encoded-input verification.
            }

            var position = borrowed.Position;
            using var remainder = new BorrowedReadOnlyRangeStream(borrowed, position,
                borrowed.Length - position, cancellationToken);
            remainder.CopyTo(Stream.Null, 64 * 1024);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure,
                snapshot is null ? [] : [new ExploreArchiveOwner(snapshot)], RetirementPrefix);
            throw;
        }

        return snapshot is { Length: 0 }
            ? ArchiveSnapshotPreparation.RunOwned(new ExploreArchiveOwner(snapshot),
                static () => (SeekableInputSnapshot?)null, RetirementPrefix + ".EmptyCleanupFailure")
            : snapshot;
    }

    /// <summary>Preserves unsupported wrapper verdicts only when no partial storage owner still requires retirement.</summary>
    /// <param name="failure">The original codec or decoded-limit failure after snapshot cleanup has run.</param>
    /// <returns>True only for the existing invalid/unsupported verdict without a known retirement prerequisite.</returns>
    private static bool IsCleanRejection(Exception failure) =>
        failure is InvalidDataException or NotSupportedException
        && AssetInputRetirement.GetRetirement(failure, RetirementPrefix + ".RejectedRetirement",
            [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null;
}
