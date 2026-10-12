using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Adapts exact script opening and known failed snapshot cleanup to the reader's existing serialized lifetime.</summary>
/// <param name="asset">The original loose or archive occurrence; ownership remains with the retained source lifetime.</param>
/// <param name="lease">The already acquired source dependency, released after all failed opening prerequisites.</param>
/// <remarks>The Shared reader serializes opening and drains all calls before disposal. At most one failed-opening
/// projection is retained; a later opening must retire it successfully before creating another cursor.</remarks>
internal sealed class ScriptContentInput(AssetSource asset, IAsyncDisposable lease) : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementStages =
    [
        ["PreEntrySnapshot.EncodedInputRetirement", "PreEntrySnapshot.DecodedInputRetirement",
            "SeekableInputSnapshot.InputRetirement"]
    ];
    private readonly AssetSource _asset = asset ?? throw new ArgumentNullException(nameof(asset));
    private readonly IAsyncDisposable _lease = lease ?? throw new ArgumentNullException(nameof(lease));
    private IAsyncDisposable? _pending;
    private MediaInputOwner? _retirement;

    /// <summary>Opens the captured occurrence off the UI thread after any previous failed-open input has retired.</summary>
    /// <param name="cancellationToken">The reader's current opening token, forwarded unchanged to the original source.</param>
    /// <returns>The original caller-owned cursor; the Shared reader owns its subsequent reads and retirement.</returns>
    /// <exception cref="ObjectDisposedException">Retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The original source or reader opening has been canceled.</exception>
    /// <remarks>Original opening failures propagate unchanged. Known archive snapshot markers remain retained ahead
    /// of the source lease, including when the reader has no successfully opened cursor to dispose.</remarks>
    internal async ValueTask<Stream> OpenReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_retirement is not null, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_pending is not null)
        {
            await _pending.DisposeAsync().ConfigureAwait(false);
            _pending = null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // Admission must finish even when cancellation arrives before the worker is scheduled.
            return await Task.Run(() => _asset.OpenRead(cancellationToken), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            _pending = AssetInputRetirement.GetRetirement(failure, "ScriptContentInput.OpenRetirement",
                RetirementStages, Array.Empty<string>());
            throw;
        }
    }

    /// <summary>Retries pending opening cleanup before releasing the original source lease, after the reader drains.</summary>
    /// <returns>The existing ordered owner's shared retirement attempt; failed prerequisites remain retryable.</returns>
    public ValueTask DisposeAsync()
    {
        _retirement ??= _pending is null ? new MediaInputOwner(_lease) : new MediaInputOwner(_pending, _lease);
        return _retirement.DisposeAsync();
    }
}
