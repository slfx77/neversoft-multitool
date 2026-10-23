// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Records a blocked UI context without pumping until the test explicitly releases all queued callbacks.</summary>
internal sealed class SourceSafeOutputTestContext : SynchronizationContext
{
    private readonly Lock _gate = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _pending = [];
    private bool _released;
    private int _posts;

    /// <summary>Gets how many continuations attempted to return to the blocked caller.</summary>
    internal int Posts => Volatile.Read(ref _posts);

    /// <summary>Queues a continuation without executing it before explicit release.</summary>
    /// <param name="d">The captured continuation.</param>
    /// <param name="state">Its original state.</param>
    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref _posts);
        lock (_gate)
        {
            if (!_released)
            {
                _pending.Enqueue((d, state));
                return;
            }
        }
        ThreadPool.QueueUserWorkItem(_ => d(state));
    }

    /// <summary>Allows a regressed writer to finish so a failed deadline does not strand its output owner.</summary>
    internal void Release()
    {
        (SendOrPostCallback Callback, object? State)[] pending;
        lock (_gate)
        {
            _released = true;
            pending = [.. _pending];
            _pending.Clear();
        }
        foreach (var (callback, state) in pending)
        {
            callback(state);
        }
    }
}
