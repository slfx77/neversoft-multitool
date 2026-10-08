namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Runs startup timers only when the test advances its monotonic clock.</summary>
internal sealed class Vid1QueueTestClock : TimeProvider
{
    private readonly object _gate = new();
    private readonly HashSet<QueueTimer> _timers = [];
    private TaskCompletionSource _changed = NewSignal();
    private long _ticks;

    /// <summary>The deterministic clock measures timestamps in TimeSpan ticks.</summary>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Reads the monotonic test time without advancing it.</summary>
    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    /// <summary>Projects the same monotonic clock onto a fixed UTC epoch.</summary>
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    /// <summary>Registers a timer which runs only when Advance reaches its deadline.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new QueueTimer(this, callback, state);
        Change(timer, dueTime, period);
        return timer;
    }

    /// <summary>Waits until a live finite deadline is registered, avoiding races with asynchronous preroll setup.</summary>
    internal async Task WaitForTimerAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (_timers.Any(timer => timer.DueTicks != long.MaxValue))
                {
                    return;
                }

                changed = _changed.Task;
            }

            await changed.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Advances nonnegative test time and invokes due callbacks outside the timer collection lock.</summary>
    internal void Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        QueueTimer[] due;
        lock (_gate)
        {
            _ticks = checked(_ticks + elapsed.Ticks);
            due = [.. _timers.Where(timer => timer.DueTicks <= _ticks)];
            foreach (var timer in due)
            {
                timer.DueTicks = timer.PeriodTicks > 0 ? checked(_ticks + timer.PeriodTicks) : long.MaxValue;
            }
        }

        foreach (var timer in due)
        {
            timer.Callback(timer.State);
        }
    }

    /// <summary>Updates a retained timer's deadline and wakes setup observers; disposed timers reject changes.</summary>
    private bool Change(QueueTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime < Timeout.InfiniteTimeSpan || period < Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(dueTime));
        }

        TaskCompletionSource changed;
        lock (_gate)
        {
            if (timer.Disposed)
            {
                return false;
            }

            timer.DueTicks = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : checked(_ticks + dueTime.Ticks);
            timer.PeriodTicks = period.Ticks;
            _timers.Add(timer);
            changed = _changed;
            _changed = NewSignal();
        }

        changed.TrySetResult();
        return true;
    }

    /// <summary>Marks a timer closed and removes it from subsequent manual-clock dispatch.</summary>
    private void Remove(QueueTimer timer)
    {
        lock (_gate)
        {
            timer.Disposed = true;
            _timers.Remove(timer);
        }
    }

    /// <summary>Creates a timer-registration signal whose continuations cannot reenter the clock lock.</summary>
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Retains the clock's private deadline state and delegates all mutations to its owning clock.</summary>
    private sealed class QueueTimer(Vid1QueueTestClock owner, TimerCallback callback, object? state) : ITimer
    {
        internal TimerCallback Callback { get; } = callback;
        internal object? State { get; } = state;
        internal long DueTicks { get; set; } = long.MaxValue;
        internal long PeriodTicks { get; set; }
        internal bool Disposed { get; set; }

        /// <summary>Requests a new deadline through the clock's synchronized timer registry.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => owner.Change(this, dueTime, period);

        /// <summary>Removes this timer from future manual-clock dispatch.</summary>
        public void Dispose() => owner.Remove(this);

        /// <summary>Performs the same immediate retirement without scheduling background work.</summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
