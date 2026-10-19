using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Texture.Pvr;

/// <summary>Retains failed texture decoder prerequisites before one existing texture-preview source lease.</summary>
/// <param name="sourceLease">The exact original lease transferred before Shared's latest-only admission.</param>
/// <remarks>Callbacks are serialized by the retained preview action. Shared owns drainage and retries; this
/// adapter only freezes the completed original failure graph and dependency order on first retirement.</remarks>
internal sealed class PvrPreviewInput(MediaInputLease sourceLease) : IAsyncDisposable
{
    private readonly MediaInputLease _sourceLease = sourceLease ?? throw new ArgumentNullException(nameof(sourceLease));
    private Exception? _failure;
    private MediaInputOwner? _retirement;

    /// <summary>Captures a decoder failure before it becomes a canceled or unavailable native preview.</summary>
    /// <param name="failure">The completed original exception containing any pending texture or archive-input markers.</param>
    /// <exception cref="InvalidOperationException">Retirement has already frozen this preview's failure graph.</exception>
    internal void CaptureFailure(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (_retirement is not null)
        {
            throw new InvalidOperationException("The texture preview input has already drained.");
        }
        if (!ReferenceEquals(_failure, failure))
        {
            _failure = _failure is null ? failure : new AggregateException(_failure, failure);
        }
    }

    /// <summary>Projects completed marked cleanup once, then asynchronously retires it before the original source.</summary>
    /// <returns>The existing ordered attempt; failed projection or release leaves the source retained for explicit retry.</returns>
    public ValueTask DisposeAsync()
    {
        if (_retirement is null)
        {
            var pending = _failure is null ? null : TextureSourceDecoding.GetInputRetirement(_failure);
            _retirement = pending is null ? new MediaInputOwner(_sourceLease) : new MediaInputOwner(pending, _sourceLease);
        }
        return _retirement.DisposeAsync();
    }
}
