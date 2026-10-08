using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Moves the existing video item operation off the UI thread without changing converter routes or results.</summary>
internal sealed class VideoConverterTabConversionOperation : IExecutableOperation<VideoConversionRequest, SfdConvertResult>
{
    private readonly VideoConversionOperation _operation = new();

    /// <summary>Runs one original conversion and preserves normal returns for Shared accounting before cancellation.</summary>
    /// <param name="request">The existing occurrence, options, output plan and inline progress callback.</param>
    /// <param name="cancellationToken">The exact token owned by the admitted Shared job.</param>
    /// <returns>The unchanged converter result; unexpected failures still stop the batch.</returns>
    public async Task<SfdConvertResult> ExecuteAsync(VideoConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Task.Run(() => _operation.ExecuteAsync(request, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Existing GUI cancellation followed the job's token state, including unqualified codec OCEs.
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
