using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool;

/// <summary>Supplies mesh-specific prerequisite projection and diagnostics to the shared retained-action owner.</summary>
internal sealed class MeshExportWorkflow : IAsyncDisposable
{
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No mesh export action owns input retirement.",
        "The mesh export action has already drained.",
        "Mesh export input preparation failed.",
        "Mesh export and input retirement failed.",
        "Mesh export cleanup reporting failed.",
        "Mesh export input retirement failed again.",
        "Mesh export retirement failed.");

    private readonly RetainedWorkflowOperation _operation;

    /// <summary>Borrows the pane's current scan, presentation and existing cancellation owner.</summary>
    /// <param name="acquireSourceLease">Synchronously retains the exact published scan before the action can yield.</param>
    /// <param name="refresh">Refreshes busy presentation while the pane remains active.</param>
    /// <param name="reportFailure">Reports the original action or cleanup failure while the pane remains active.</param>
    /// <param name="cancel">Stops the existing operation coordinator without disposing controls used by an active action.</param>
    /// <exception cref="ArgumentNullException">A required callback is null.</exception>
    internal MeshExportWorkflow(Func<MediaInputLease> acquireSourceLease, Action refresh,
        Action<Exception> reportFailure, Action cancel)
    {
        _operation = new RetainedWorkflowOperation(acquireSourceLease, DdxCompanionTextureCache.GetRetirement,
            refresh, reportFailure, cancel, Messages);
    }

    /// <summary>Gets whether a picker, export or completion callback still owns the pane's export surface.</summary>
    internal bool IsBusy => _operation.IsBusy;

    /// <summary>Tracks the entire action and captures its input lease before its first asynchronous boundary.</summary>
    /// <param name="action">Captures options and performs picker selection, processing and result publication.</param>
    /// <returns>Completion after the action and its source release settle, or immediate completion when unavailable.</returns>
    /// <exception cref="ArgumentNullException">The action is null.</exception>
    internal Task RunAsync(Func<Task> action) => _operation.RunAsync(action);

    /// <summary>Captures the current action's input-failure receiver before processing moves to a worker.</summary>
    /// <returns>A stable receiver for this admitted action, never rebound to a later action or source.</returns>
    /// <remarks>Invoke only before the admitted action drains. Repeated prerequisites are retained once by reference.</remarks>
    /// <exception cref="InvalidOperationException">There is no admitted export action.</exception>
    internal Action<Exception> CaptureInputFailure() => _operation.CaptureInputFailure();

    /// <summary>Stops admission, cancels processing once and drains callbacks before retrying failed input cleanup.</summary>
    /// <returns>The current retirement attempt; failed cleanup remains explicitly retryable.</returns>
    public ValueTask DisposeAsync() => _operation.DisposeAsync();
}
