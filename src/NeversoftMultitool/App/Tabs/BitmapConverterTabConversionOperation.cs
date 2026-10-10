using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Keeps the existing synchronous bitmap converter off the native presenter's UI thread.</summary>
internal sealed class BitmapConverterTabConversionOperation :
    IExecutableOperation<BitmapConversionRequest, BitmapConversionOutcome>
{
    private readonly BitmapConversionOperation _operation = new();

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
            return await Task.Run(() => _operation.ExecuteAsync(request, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Legacy decoders may omit the token; Shared identifies its own cooperative cancellation.
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
