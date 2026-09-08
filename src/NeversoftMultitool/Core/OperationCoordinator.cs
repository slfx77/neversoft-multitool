using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core;

/// <summary>
///     Serializes ownership of a shared operation surface. Beginning a new
///     operation cancels its predecessor and advances the generation, but the
///     predecessor keeps ownership of its cancellation source until its own
///     terminal path calls <see cref="OperationLease.Complete" />.
/// </summary>
internal sealed class OperationCoordinator : IDisposable
{
    private readonly object _sync = new();
    private OperationLease? _current;
    private bool _disposed;
    private long _latestGeneration;

    public void Dispose()
    {
        OperationLease? current;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _latestGeneration = unchecked(_latestGeneration + 1);
            current = _current;
            current?.MarkCancellationRequested();
            _current = null;
        }

        // Do not dispose the source here. The operation may still read its
        // Token while unwinding and will dispose the source from Complete().
        current?.DispatchCancellation();
    }

    /// <summary>
    ///     Installs a new current operation and requests cancellation of the
    ///     previous one without disposing resources that its worker still uses.
    /// </summary>
    public OperationLease Begin()
    {
        OperationLease? previous;
        OperationLease operation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            operation = new OperationLease(this, checked(++_latestGeneration));
            previous = _current;
            previous?.MarkCancellationRequested();
            _current = operation;
        }

        previous?.DispatchCancellation();
        return operation;
    }

    /// <summary>
    ///     Cancels exactly the operation that currently owns the shared surface.
    ///     The returned lease can be used to publish a cancellation message only
    ///     if it is still the latest generation.
    /// </summary>
    public OperationLease? CancelCurrent()
    {
        OperationLease? current;
        lock (_sync)
        {
            current = _current;
            current?.MarkCancellationRequested();
        }

        // Cancellation invokes registrations synchronously. Never run foreign
        // callbacks while holding the coordinator ownership lock.
        current?.DispatchCancellation();
        return current;
    }

    private bool TryApply(OperationLease operation, Action mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);

        lock (_sync)
        {
            if (_disposed
                || operation.Generation != _latestGeneration
                || !ReferenceEquals(_current, operation))
            {
                return false;
            }

            // Keep the ownership check and mutation atomic with respect to a
            // concurrent Begin. UI mutations passed here are intentionally
            // small and must not call back into long-running work.
            mutation();
            return true;
        }
    }

    private bool Complete(OperationLease operation, Action? whenCurrent)
    {
        if (!operation.TryBeginCompletion())
        {
            return false;
        }

        var wasCurrent = false;
        try
        {
            lock (_sync)
            {
                if (!_disposed && ReferenceEquals(_current, operation))
                {
                    wasCurrent = true;
                    _current = null;
                    whenCurrent?.Invoke();
                }
            }
        }
        finally
        {
            operation.DisposeSource();
        }

        return wasCurrent;
    }

    /// <summary>
    ///     Per-operation lifetime handle. The token source is intentionally
    ///     private: supersession may cancel it, but only Complete disposes it.
    /// </summary>
    [SuppressMessage("Reliability", "CA1001",
        Justification =
            "The token source is owned for the lease's lifetime and disposed by Complete() under " +
            "_sourceSync. The type is deliberately not IDisposable so a caller cannot dispose it " +
            "with `using` while the operation is still running.")]
    internal sealed class OperationLease
    {
        private readonly OperationCoordinator _owner;
        private readonly CancellationTokenSource _source = new();
        private readonly object _sourceSync = new();
        private int _cancellationRequested;
        private int _completionStarted;
        private bool _sourceDisposed;

        internal OperationLease(OperationCoordinator owner, long generation)
        {
            _owner = owner;
            Generation = generation;
        }

        internal long Generation { get; }

        public CancellationToken Token
        {
            get
            {
                lock (_sourceSync)
                {
                    return _source.Token;
                }
            }
        }

        /// <summary>
        ///     True as soon as the coordinator accepts cancellation intent,
        ///     before callbacks on the token source are dispatched.
        /// </summary>
        internal bool CancellationRequested =>
            Volatile.Read(ref _cancellationRequested) != 0;

        /// <summary>
        ///     Applies a progress or status mutation only while this remains the
        ///     active operation in the newest generation. Dispatcher callbacks
        ///     arriving after completion are rejected even if no replacement ran.
        /// </summary>
        public bool TryApply(Action mutation)
        {
            return _owner.TryApply(this, mutation);
        }

        /// <summary>
        ///     Applies a successful terminal mutation only while this lease is
        ///     current and no cancellation intent has been accepted. Both
        ///     decisions are made while the coordinator ownership lock is held.
        /// </summary>
        public bool TryApplyUnlessCancellationRequested(Action mutation)
        {
            ArgumentNullException.ThrowIfNull(mutation);
            var applied = false;
            _owner.TryApply(this, () =>
            {
                if (CancellationRequested)
                {
                    return;
                }

                mutation();
                applied = true;
            });
            return applied;
        }

        /// <summary>
        ///     Ends this operation. The optional shared-surface teardown runs only
        ///     when this lease is still the active owner.
        /// </summary>
        public bool Complete(Action? whenCurrent = null)
        {
            return _owner.Complete(this, whenCurrent);
        }

        internal void MarkCancellationRequested()
        {
            Interlocked.Exchange(ref _cancellationRequested, 1);
        }

        internal void DispatchCancellation()
        {
            // Callers mark intent while holding the coordinator lock. Repeat
            // the idempotent mark here so this source-level operation remains
            // safe if another internal caller is added later.
            MarkCancellationRequested();
            lock (_sourceSync)
            {
                if (_sourceDisposed || _source.IsCancellationRequested)
                {
                    return;
                }

                _source.Cancel();
            }
        }

        internal bool TryBeginCompletion()
        {
            return Interlocked.Exchange(ref _completionStarted, 1) == 0;
        }

        internal void DisposeSource()
        {
            lock (_sourceSync)
            {
                if (_sourceDisposed)
                {
                    return;
                }

                _sourceDisposed = true;
                _source.Dispose();
            }
        }
    }
}
