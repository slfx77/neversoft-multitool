using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool;

/// <summary>Retains mesh export inputs across pickers and processing, with one complete action admitted per pane.</summary>
internal sealed class MeshExportWorkflow : IAsyncDisposable
{
    private readonly Func<MediaInputLease> _acquireSourceLease;
    private readonly Action _cancel;
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly Action<Exception> _reportFailure;
    private readonly List<(MediaInputLease Lease, Exception Failure)> _failedLeases = [];
    private Task? _actionDrain;
    private Task? _retirement;
    private Exception? _cancellationFailure;
    private bool _disposed;

    /// <summary>Borrows the pane's current scan, presentation and existing cancellation owner.</summary>
    /// <param name="acquireSourceLease">Synchronously retains the exact published scan before the action can yield.</param>
    /// <param name="refresh">Refreshes busy presentation while the pane remains active.</param>
    /// <param name="reportFailure">Reports the original action or cleanup failure while the pane remains active.</param>
    /// <param name="cancel">Stops the existing operation coordinator without disposing controls used by an active action.</param>
    internal MeshExportWorkflow(Func<MediaInputLease> acquireSourceLease, Action refresh,
        Action<Exception> reportFailure, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(acquireSourceLease);
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(reportFailure);
        ArgumentNullException.ThrowIfNull(cancel);
        _acquireSourceLease = acquireSourceLease;
        _reportFailure = reportFailure;
        _cancel = cancel;
        _operation = new ExclusiveWorkflowOperation(refresh, refresh, reportFailure);
    }

    /// <summary>Whether a picker, export or completion callback still owns the pane's export surface.</summary>
    internal bool IsBusy => _operation.IsBusy;

    /// <summary>Tracks the entire action and captures its input lease before its first asynchronous boundary.</summary>
    /// <param name="action">Captures options and performs picker selection, processing and result publication.</param>
    /// <returns>Completion after the action and its source release have settled, or immediate completion when unavailable.</returns>
    internal Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _operation.RunAsync(() => RunRetainedAsync(action));
    }

    /// <summary>Stops admission, cancels processing once and drains callbacks before retrying failed input cleanup.</summary>
    /// <returns>The current retirement attempt; a failed attempt can be retried without canceling or disposing controls again.</returns>
    public ValueTask DisposeAsync()
    {
        if (_retirement is null || _retirement.IsFaulted)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion.Task;
            _ = CompleteRetirementAsync(completion);
        }
        return new ValueTask(_retirement);
    }

    /// <summary>Publishes a retirement marker before cancellation callbacks can reenter disposal.</summary>
    /// <param name="completion">The already published retirement attempt.</param>
    private async Task CompleteRetirementAsync(TaskCompletionSource completion)
    {
        try
        {
            await RetireAsync();
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    /// <summary>Preserves both original failures when processing and its independent input release fail together.</summary>
    /// <param name="action">The already admitted picker and export continuation.</param>
    /// <returns>Completion after processing and input release, retaining failed cleanup handles for retirement.</returns>
    private async Task RunRetainedAsync(Func<Task> action)
    {
        if (_disposed)
        {
            return;
        }
        var lease = _acquireSourceLease();
        Exception? actionFailure = null;
        try { await action(); }
        catch (Exception error) { actionFailure = error; }
        try
        {
            await lease.DisposeAsync();
        }
        catch (Exception cleanupFailure)
        {
            _failedLeases.Add((lease, cleanupFailure));
            if (actionFailure is not null)
            {
                throw new AggregateException("Mesh export and input retirement failed.", actionFailure, cleanupFailure);
            }
            // Cleanup alone remains retryable; it must not permanently fault the shared action drain.
            if (!_disposed)
            {
                try { _reportFailure(cleanupFailure); }
                catch (Exception reportingFailure)
                {
                    throw new AggregateException("Mesh export cleanup reporting failed.", cleanupFailure, reportingFailure);
                }
            }
        }
        if (actionFailure is not null)
        {
            ExceptionDispatchInfo.Capture(actionFailure).Throw();
        }
    }

    /// <summary>Visits retained cleanup handles on every failed retirement attempt without releasing active inputs early.</summary>
    /// <returns>Completion after all actions drain and every retained lease is visited.</returns>
    private async Task RetireAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _actionDrain = _operation.DisposeAsync().AsTask();
            try { _cancel(); }
            catch (Exception error) { _cancellationFailure = error; }
        }
        List<Exception> failures = [];
        if (_cancellationFailure is not null)
        {
            failures.Add(_cancellationFailure);
        }
        try { await _actionDrain!; }
        catch (Exception error) { failures.Add(error); }
        foreach (var retained in _failedLeases.ToArray())
        {
            try
            {
                await retained.Lease.DisposeAsync();
                _failedLeases.Remove(retained);
            }
            catch (Exception error)
            {
                failures.Add(new AggregateException("Mesh export input retirement failed again.", retained.Failure, error));
            }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Mesh export retirement failed.", failures);
        }
    }
}
