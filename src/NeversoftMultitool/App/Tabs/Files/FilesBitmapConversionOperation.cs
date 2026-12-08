// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>
///     The Bitmaps view's per-file conversion step, moved with its export into Explore &gt; Assets
///     (<see cref="FilesBitmapExtraction" />): it runs the existing synchronous bitmap converter
///     (<see cref="BitmapConversionOperations" />) on a worker, off the UI thread that admits the batch.
/// </summary>
internal sealed class FilesBitmapConversionOperation :
    IExecutableOperation<BitmapConversionRequest, BitmapConversionOutcome>
{
    /// <summary>Runs one unchanged conversion before the sequential batch admits its next file.</summary>
    /// <param name="request">The borrowed source, captured width and planned output path.</param>
    /// <param name="cancellationToken">The batch's token, independent of source navigation.</param>
    /// <returns>The existing result, without changing the expected-failure or publication policy.</returns>
    /// <exception cref="OperationCanceledException">The batch is canceled while this file is converted.</exception>
    public async Task<BitmapConversionOutcome> ExecuteAsync(BitmapConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Task.Run(() => BitmapConversionOperations.ExecuteAsync(request, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            // The conversion retained marked inputs before the batch consumes the cancellation. A legacy decoder's
            // cancellation for another token keeps its original diagnostics.
            if (error.CancellationToken == cancellationToken)
            {
                throw;
            }

            throw BitmapConversion.PreserveCancellation(error, cancellationToken);
        }
    }
}
