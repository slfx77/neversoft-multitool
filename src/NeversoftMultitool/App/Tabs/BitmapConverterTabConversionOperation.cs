using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Keeps the existing synchronous bitmap converter off the native presenter's UI thread.</summary>
internal sealed class BitmapConverterTabConversionOperation :
    IExecutableOperation<BitmapConversionRequest, BitmapConversionOutcome>
{
    /// <summary>Runs one unchanged portable conversion before the shared sequential job admits its next item.</summary>
    /// <param name="request">The borrowed source, captured width and preflighted original output path.</param>
    /// <param name="cancellationToken">The admitted Shared job's token, independent of source navigation.</param>
    /// <returns>The existing result without changing expected-failure or publication policy.</returns>
    /// <exception cref="OperationCanceledException">The admitted job is canceled while processing this item.</exception>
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
            // The portable operation retained marked inputs before Shared consumes cooperative cancellation.
            // Keep original diagnostics when adapting a legacy decoder's unqualified token.
            if (error.CancellationToken == cancellationToken)
            {
                throw;
            }
            throw BitmapConversion.PreserveCancellation(error, cancellationToken);
        }
    }
}
