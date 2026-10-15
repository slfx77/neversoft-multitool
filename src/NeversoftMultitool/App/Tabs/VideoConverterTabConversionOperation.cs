using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Moves the existing video item operation off the UI thread without changing converter routes or results.</summary>
internal sealed class VideoConverterTabConversionOperation : IExecutableOperation<VideoConverterTabConversionInput, SfdConvertResult>
{
    private readonly VideoConversionOperation _operation = new();

    /// <summary>Runs one original conversion and preserves normal returns for Shared accounting before cancellation.</summary>
    /// <param name="request">The existing occurrence, options, output plan and inline progress callback.</param>
    /// <param name="cancellationToken">The exact token owned by the admitted Shared job.</param>
    /// <returns>The unchanged converter result; unexpected failures still stop the batch.</returns>
    public async Task<SfdConvertResult> ExecuteAsync(VideoConverterTabConversionInput request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Task.Run(() => _operation.ExecuteAsync(request.Request, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            request.CaptureInputFailure(error);
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                // Keep original marked prerequisites before applying the existing GUI own-token policy.
                throw new OperationCanceledException(cancellationToken);
            }
            throw;
        }
    }
}
