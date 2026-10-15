using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Runs the common bitmap converter as a Shared operation with recoverable per-item failures.</summary>
internal sealed class BitmapConversionOperation : IExecutableOperation<BitmapConversionRequest, BitmapConversionOutcome>
{
    /// <summary>Converts one captured input while releasing its pixel result before the batch advances.</summary>
    /// <param name="request">The immutable source, width and destination plan owned by the caller.</param>
    /// <param name="cancellationToken">Independent job cancellation, never linked to source navigation.</param>
    /// <returns>Scalar decoded metadata or an expected GUI failure retaining any failed input owner.</returns>
    /// <exception cref="OperationCanceledException">The requested job cancellation stops batch execution.</exception>
    /// <remarks>The explicit CLI policy propagates original exceptions. Returned GUI owners must be collected from
    /// terminal job results even when cancellation prevents the ordinary completion callback.</remarks>
    public Task<BitmapConversionOutcome> ExecuteAsync(BitmapConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = BitmapConversion.Execute(request.Source, request.Width, request.OutputPath, cancellationToken);
            return Task.FromResult(new BitmapConversionOutcome(result.Decoded.Success, result.LevelsWritten,
                result.Decoded.ErrorMessage, result.Decoded.Width, result.Decoded.Height,
                result.Decoded.WidthAutoDetected));
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            request.CaptureInputFailure?.Invoke(error);
            RetainCancellationRetirement(request, error);
            throw;
        }
        catch (Exception error) when (request.FailurePolicy == BitmapConversionFailurePolicy.RecoverExpectedFailures &&
                                     (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                         ArgumentException or NotSupportedException))
        {
            request.CaptureInputFailure?.Invoke(error);
            var retirement = BitmapConversion.GetRetirement(error);
            if (cancellationToken.IsCancellationRequested)
            {
                RetainCancellationRetirement(request, error);
                throw BitmapConversion.PreserveCancellation(error, cancellationToken);
            }
            return Task.FromResult(new BitmapConversionOutcome(false, 0, error.Message,
                InputRetirement: retirement));
        }
        catch (Exception error)
        {
            request.CaptureInputFailure?.Invoke(error);
            throw;
        }
    }

    /// <summary>Retains marked inputs before an owning sequential job consumes a cooperative cancellation exception.</summary>
    /// <param name="request">The immutable captured request with an optional job-local retirement observer.</param>
    /// <param name="error">The completed original failure whose known cleanup markers must remain reachable.</param>
    /// <remarks>The observer never disposes inputs; its caller drains execution before ordered input/source retirement.</remarks>
    private static void RetainCancellationRetirement(BitmapConversionRequest request, Exception error)
    {
        if (BitmapConversion.GetRetirement(error) is { } retirement)
        {
            request.RetainCancellationRetirement?.Invoke(retirement);
        }
    }
}
