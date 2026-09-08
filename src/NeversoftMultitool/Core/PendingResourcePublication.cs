namespace NeversoftMultitool.Core;

/// <summary>
///     Owns completed, unpublished resources until a consumer claims them or the
///     producer/lifetime cancels. Construct only after all producer reads finish.
///     A successful claim transfers cleanup responsibility to the consumer; later
///     cancellation must not dispose resources that consumer may still be using.
/// </summary>
internal sealed class PendingResourcePublication : IDisposable
{
    private const int Pending = 0;
    private const int Published = 1;
    private const int Discarded = 2;
    private Action? _discard;
    private int _state;
    private Action? _unregisterCancellation;

    public PendingResourcePublication(Action discard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(discard);
        _discard = discard;
        var registration = cancellationToken.Register(
            static state => ((PendingResourcePublication)state!).Dispose(), this);
        // Publish a reference only after the registration struct is complete;
        // the cancellation callback must not race a partially assigned struct.
        Interlocked.Exchange(ref _unregisterCancellation, () => registration.Unregister());
        // Register can invoke synchronously for an already-cancelled token, or
        // concurrently before the returned registration is assigned above.
        if (Volatile.Read(ref _state) != Pending)
        {
            UnregisterCancellation();
        }
    }

    /// <summary>Discards only unpublished resources, at most once. The callback should not throw.</summary>
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _state, Discarded, Pending) != Pending)
        {
            return;
        }

        try
        {
            Interlocked.Exchange(ref _discard, null)?.Invoke();
        }
        finally
        {
            // Non-blocking even when this is itself the cancellation callback.
            UnregisterCancellation();
        }
    }

    /// <summary>Exactly one claimant can acquire the resources; cancelled/discarded work cannot publish.</summary>
    public bool TryPublish()
    {
        if (Interlocked.CompareExchange(ref _state, Published, Pending) != Pending)
        {
            return false;
        }

        Interlocked.Exchange(ref _discard, null);
        UnregisterCancellation();
        return true;
    }

    private void UnregisterCancellation()
    {
        Interlocked.Exchange(ref _unregisterCancellation, null)?.Invoke();
    }
}
