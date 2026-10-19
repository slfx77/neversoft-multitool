using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Lazily owns one prepared VID1 audio track and drains it before another track reuses the input cursor.</summary>
/// <remarks>Shared serializes decoder operations. Concurrent preparation is rejected rather than queued. Shutdown
/// closes admission and drains accepted preparation; the session cancels its preparation token before shutdown.
/// Catalog storage is proportional to track identities, with at most one retained source or unfinished retirement.</remarks>
internal sealed class Vid1AudioTrackOwner : IAsyncDisposable
{
    private const string CleanupFailureKey = "Vid1AudioTrackOwner.CleanupFailure";
    private readonly Lock _gate = new();
    private readonly HashSet<string> _trackIds;
    private readonly Func<string, CancellationToken, Task<ISeekableAudioSource>> _prepareAsync;
    private MediaInputOwner? _retained;
    private ISeekableAudioSource? _current;
    private string? _currentTrackId;
    private Task? _operation;
    private Task? _retirement;
    private bool _closed;

    /// <summary>Copies the supported identities without opening a decoder or retaining any decoded audio.</summary>
    /// <param name="supportedTrackIds">Distinct nonblank exact track identities; the caller retains its catalog.</param>
    /// <param name="prepareAsync">Prepares the requested track at frame zero, transferring its ready source on return.
    /// A failed factory owns its cleanup and identifies unfinished resources with StreamingMediaProcess.RetirementDataKey.
    /// The factory must not reuse the shared input until invoked, after previous retirement has completed.</param>
    /// <exception cref="ArgumentException">A track identity is blank or duplicated.</exception>
    /// <exception cref="ArgumentNullException">The catalog or factory is null.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Sonar", "S3236", Justification =
        "A rejected catalog element belongs to the caller-facing supportedTrackIds parameter; reporting the local id variable would change the constructor exception contract.")]
    internal Vid1AudioTrackOwner(IReadOnlyList<string> supportedTrackIds,
        Func<string, CancellationToken, Task<ISeekableAudioSource>> prepareAsync)
    {
        ArgumentNullException.ThrowIfNull(supportedTrackIds);
        ArgumentNullException.ThrowIfNull(prepareAsync);
        _trackIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in supportedTrackIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(supportedTrackIds));
            if (!_trackIds.Add(id))
            {
                throw new ArgumentException("VID1 audio track identities must be distinct.", nameof(supportedTrackIds));
            }
        }
        _prepareAsync = prepareAsync;
    }

    /// <summary>The borrowed ready source, or null during preparation, failed retirement or shutdown.</summary>
    internal ISeekableAudioSource? Current
    {
        get { lock (_gate) { return _current; } }
    }

    /// <summary>The exact ready identity, published only after successful uncanceled preparation.</summary>
    internal string? CurrentTrackId
    {
        get { lock (_gate) { return _currentTrackId; } }
    }

    /// <summary>Whether Current and CurrentTrackId describe a successfully prepared, unretired source.</summary>
    internal bool IsReady
    {
        get { lock (_gate) { return _current is not null; } }
    }

    /// <summary>Reuses the ready track or fully retires its predecessor before lazily preparing the requested track.</summary>
    /// <param name="trackId">One exact identity from the supported catalog.</param>
    /// <param name="cancellationToken">Cancels admission and factory work; cleanup always drains without this token.</param>
    /// <returns>The borrowed ready source. Same-track requests preserve its existing cursor.</returns>
    /// <exception cref="ObjectDisposedException">Shutdown has closed admission.</exception>
    /// <exception cref="NotSupportedException">The exact track identity is unavailable.</exception>
    /// <exception cref="InvalidOperationException">Another preparation is still in progress.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled before readiness was published.</exception>
    internal Task<ISeekableAudioSource> EnsureTrackAsync(string trackId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trackId);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_trackIds.Contains(trackId))
            {
                throw new NotSupportedException("The requested VID1 audio track is unavailable.");
            }
            if (_operation is { IsCompleted: false })
            {
                throw new InvalidOperationException("A VID1 audio track operation is already in progress.");
            }
            if (_current is { } current && _currentTrackId == trackId)
            {
                return Task.FromResult(current);
            }
            _current = null;
            _currentTrackId = null;
            var preparation = PrepareAsync(trackId, cancellationToken);
            _operation = preparation;
            return preparation;
        }
    }

    /// <summary>Retires active or failed audio without closing later track admission, for video-only selection.</summary>
    /// <param name="cancellationToken">Cancels admission before cleanup; accepted cleanup itself is uncancellable.</param>
    /// <returns>Completion after actual retirement; failure retains the same source and blocks subsequent preparation.</returns>
    /// <exception cref="ObjectDisposedException">Shutdown has closed admission.</exception>
    /// <exception cref="InvalidOperationException">Another track operation is still in progress.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled before cleanup began.</exception>
    internal Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (_operation is { IsCompleted: false })
            {
                throw new InvalidOperationException("A VID1 audio track operation is already in progress.");
            }
            _current = null;
            _currentTrackId = null;
            _operation = ClearCoreAsync(cancellationToken);
            return _operation;
        }
    }

    /// <summary>Closes admission, drains accepted preparation and retries unfinished source retirement on later calls.</summary>
    /// <returns>The shared current retirement attempt, preserving actual cleanup failure until a successful retry.</returns>
    /// <remarks>Preparation failures remain observable through their original request; shutdown does not replace them
    /// with cancellation or start another decoder. Successfully retired sources are never disposed again.</remarks>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _closed = true;
            _current = null;
            _currentTrackId = null;
            if (_retirement is null || _retirement.IsFaulted || _retirement.IsCanceled)
            {
                _retirement = DisposeCoreAsync();
            }
            return new ValueTask(_retirement);
        }
    }

    /// <summary>Publishes its task before callbacks and owns only a returned source or an explicitly identified partial owner.</summary>
    /// <param name="trackId">The admitted exact track identity.</param>
    /// <param name="token">The original caller token, never retained after this request completes.</param>
    /// <returns>The source only after complete successful readiness and the final admission check.</returns>
    private async Task<ISeekableAudioSource> PrepareAsync(string trackId, CancellationToken token)
    {
        await Task.Yield();
        try
        {
            await RetireCurrentAsync().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
            throw;
        }
        token.ThrowIfCancellationRequested();
        lock (_gate) { ObjectDisposedException.ThrowIf(_closed, this); }
        try
        {
            Task<ISeekableAudioSource> preparation;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                token.ThrowIfCancellationRequested();
                preparation = _prepareAsync(trackId, token);
            }
            var source = await preparation.ConfigureAwait(false)
                ?? throw new InvalidDataException("VID1 audio preparation returned no source.");
            _retained = new MediaInputOwner(source);
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                _current = source;
                _currentTrackId = trackId;
            }
            return source;
        }
        catch (Exception failure)
        {
            var partial = failure.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
            if (_retained is null && partial is not null && !ReferenceEquals(partial, this))
            {
                _retained = new MediaInputOwner(partial);
            }
            try
            {
                await RetireCurrentAsync().ConfigureAwait(false);
                if (partial is not null && !ReferenceEquals(partial, this))
                {
                    failure.Data.Remove(StreamingMediaProcess.RetirementDataKey);
                }
            }
            catch (Exception cleanup)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
                failure.Data[CleanupFailureKey] = cleanup;
            }
            throw;
        }
    }

    /// <summary>Drains the only accepted factory before attempting actual retryable source retirement.</summary>
    /// <returns>Completion after all accepted work and retained owners have drained.</returns>
    /// <remarks>The original preparation task retains its failure for the requesting caller. Shutdown observes that
    /// completed failure before retiring retained resources; an actual retirement failure still propagates unchanged.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1075", Justification =
        "Shutdown observes the accepted preparation task without repeating its caller-owned failure, then performs actual ordered retirement whose failure must remain observable.")]
    private async Task DisposeCoreAsync()
    {
        await Task.Yield();
        Task? operation;
        lock (_gate) { operation = _operation; }
        if (operation is not null)
        {
            try { await operation.ConfigureAwait(false); }
            catch (Exception) { /* The original request retains its preparation failure; retirement still must drain. */ }
        }
        await RetireCurrentAsync().ConfigureAwait(false);
    }

    /// <summary>Publishes the clear task before callbacks, then retires audio without retaining caller cancellation.</summary>
    /// <param name="token">Cancels before cleanup starts.</param>
    /// <returns>Actual retirement completion without closing subsequent track admission.</returns>
    private async Task ClearCoreAsync(CancellationToken token)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        lock (_gate) { ObjectDisposedException.ThrowIf(_closed, this); }
        await RetireCurrentAsync().ConfigureAwait(false);
    }

    /// <summary>Forgets an owned source only after its ordered retirement has actually succeeded.</summary>
    /// <returns>Actual cleanup completion; failure retains the same owner for explicit retry.</returns>
    private async Task RetireCurrentAsync()
    {
        if (_retained is { } owner)
        {
            try { await owner.DisposeAsync().ConfigureAwait(false); }
            catch (Exception failure)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
                throw;
            }
            _retained = null;
        }
    }
}
