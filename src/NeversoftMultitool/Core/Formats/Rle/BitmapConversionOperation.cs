using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Runs the common bitmap converter as a Shared operation with recoverable per-item failures.</summary>
internal sealed class BitmapConversionOperation : IExecutableOperation<BitmapConversionRequest, BitmapConversionOutcome>
{
    /// <summary>Converts one captured input while releasing its pixel result before the batch advances.</summary>
    /// <param name="request">The immutable source, width and destination plan owned by the caller.</param>
    /// <param name="cancellationToken">Independent job cancellation, never linked to source navigation.</param>
    /// <returns>A compact success or expected-failure result; successful earlier items remain untouched.</returns>
    /// <exception cref="OperationCanceledException">The requested job cancellation stops batch execution.</exception>
    public Task<BitmapConversionOutcome> ExecuteAsync(BitmapConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = BitmapConversion.Execute(request.Source, request.Width, request.OutputPath, cancellationToken);
            return Task.FromResult(new BitmapConversionOutcome(result.Decoded.Success, result.LevelsWritten,
                result.Decoded.ErrorMessage));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new BitmapConversionOutcome(false, 0, error.Message));
        }
    }
}
