// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Prepares headerless PAK LZSS coordinates in bounded private storage without container arrays.</summary>
internal static class PakLzssSnapshot
{
    private const string RetirementPrefix = "PakLzssSnapshot.Input";

    /// <summary>Decodes the complete borrowed encoded extent while retaining the existing managed-array budgets.</summary>
    /// <param name="borrowed">Readable, seekable input at its encoded start; the caller retains ownership.</param>
    /// <param name="cancellationToken">Cancels bounded reads, generated writes and final admission.</param>
    /// <returns>The owning decoded snapshot at zero, including a valid empty snapshot.</returns>
    internal static SeekableInputSnapshot Create(Stream borrowed, CancellationToken cancellationToken = default) =>
        Create(borrowed, Array.MaxLength, cancellationToken);

    /// <summary>Decodes headerless LZSS into a private file with an explicit decoded-output budget.</summary>
    /// <param name="borrowed">Readable, seekable input borrowed unchanged until decoding finishes.</param>
    /// <param name="maximumDecodedBytes">Inclusive decoded budget between zero and Array.MaxLength.</param>
    /// <param name="cancellationToken">Cancels encoded reads, generated writes and final admission.</param>
    /// <returns>An owning read-only snapshot containing the complete decoded prefix, even when empty.</returns>
    /// <exception cref="ArgumentNullException">The borrowed input is null.</exception>
    /// <exception cref="ArgumentException">The borrowed input cannot read and seek.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The decoded budget is outside the supported array range.</exception>
    /// <exception cref="NotSupportedException">Encoded input or decoded output exceeds its retained budget.</exception>
    /// <exception cref="IOException">Encoded input, private storage or retirement fails, or the source changes extent.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled with the original caller token.</exception>
    /// <remarks>
    /// Headerless partial final tokens retain the original successful-prefix meaning. Empty output is not
    /// rejected here; the primary table probe and companion interpretation remain separate. Working memory
    /// is fixed decoder state; temporary storage is proportional to decoded bytes. Neither source failures
    /// nor storage failures become unsupported-wrapper verdicts. Partial-file retirement markers propagate.
    /// </remarks>
    internal static SeekableInputSnapshot Create(Stream borrowed, long maximumDecodedBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(borrowed);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumDecodedBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumDecodedBytes, Array.MaxLength);
        if (!borrowed.CanRead || !borrowed.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(borrowed));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var end = borrowed.Length;
        var start = borrowed.Position;
        if (start < 0 || end < start)
        {
            throw new IOException("The source cursor is outside its declared extent.");
        }
        if (end - start > Array.MaxLength)
        {
            throw new NotSupportedException("The encoded source exceeds the input byte budget.");
        }

        try
        {
            using var encoded = new BorrowedReadOnlyRangeStream(borrowed, start, end - start, cancellationToken);
            return SeekableInputSnapshot.CreateGenerated((output, token) =>
            {
                LzssDecoder.DecodeToEnd(encoded, output, token);
                token.ThrowIfCancellationRequested();
                borrowed.Position = end;
                if (borrowed.ReadByte() != -1 || borrowed.Length != end)
                {
                    throw new IOException("The encoded source changed length while reading.");
                }
                token.ThrowIfCancellationRequested();
            }, maximumDecodedBytes, cancellationToken);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [], RetirementPrefix);
            throw;
        }
    }
}
