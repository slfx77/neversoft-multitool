using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     One owner for the Mesh tab's shared progress, Convert, and Cancel surface.
///     Batch/render work and animated exports use the same generation stream so
///     callbacks from either controller cannot overwrite a newer operation.
/// </summary>
/// <param name="progressBar">The existing pane progress display.</param>
/// <param name="convertButton">The existing conversion command.</param>
/// <param name="cancelButton">The existing cancellation command.</param>
/// <param name="captureStatus">Returns the immutable scope captured at complete export-action admission.</param>
internal sealed class MeshConverterTabOperationCoordinator(
    ProgressBar progressBar,
    Button convertButton,
    Button cancelButton,
    Func<ScopedWindowWorkflowServices> captureStatus) : IDisposable
{
    private readonly OperationCoordinator _operations = new();
    private Operation? _latestStatusOperation;
    private bool _disposed;

    /// <summary>Begins the existing operation and retains its status through completion until a successor replaces it.</summary>
    /// <param name="label">The original global-progress label.</param>
    /// <param name="indeterminate">Whether processing has not yet supplied a measurable total.</param>
    /// <returns>The existing cancellation/progress lease with immutable status authority.</returns>
    public Operation Begin(string label, bool indeterminate = false)
    {
        var status = captureStatus();
        var lease = _operations.Begin();
        var progressScope = GlobalProgress.Begin(label, indeterminate);
        var cancellationRegistration = lease.Token.Register(progressScope.Dispose);
        var operation = new Operation(this, lease, progressScope, cancellationRegistration, status);
        _latestStatusOperation = operation;

        lease.TryApply(() =>
        {
            convertButton.Visibility = Visibility.Collapsed;
            cancelButton.Visibility = Visibility.Visible;
            progressBar.Visibility = Visibility.Visible;
            progressBar.IsIndeterminate = indeterminate;
            progressBar.Value = 0;
        });

        return operation;
    }

    /// <summary>Cancels only the operation currently represented by the button.</summary>
    public bool CancelCurrent()
    {
        var operation = _latestStatusOperation;
        var cancelled = _operations.CancelCurrent();
        if (cancelled == null)
        {
            return false;
        }

        if (operation is not null && ReferenceEquals(operation.Lease, cancelled))
        {
            operation.SetStatus("Operation cancelled");
        }
        return true;
    }

    /// <summary>Closes operation admission and invalidates queued or retained status before cancellation callbacks run.</summary>
    public void Dispose()
    {
        _disposed = true;
        _operations.Dispose();
    }

    private bool SetProgress(Operation operation, double value, Action? additionalMutation) =>
        operation.Lease.TryApply(() =>
        {
            additionalMutation?.Invoke();
            progressBar.Value = value;
        });

    private void Complete(Operation operation)
    {
        operation.ProgressScope.Dispose();
        operation.CancellationRegistration.Dispose();
        operation.Lease.Complete(() =>
        {
            cancelButton.Visibility = Visibility.Collapsed;
            convertButton.Visibility = Visibility.Visible;
            progressBar.IsIndeterminate = false;
            progressBar.Visibility = Visibility.Collapsed;
        });
    }

    internal sealed class Operation
    {
        private readonly MeshConverterTabOperationCoordinator _owner;
        private int _completionStarted;
        private readonly ScopedWindowWorkflowServices _status;

        internal Operation(
            MeshConverterTabOperationCoordinator owner,
            OperationCoordinator.OperationLease lease,
            IGlobalProgressScope progressScope,
            CancellationTokenRegistration cancellationRegistration,
            ScopedWindowWorkflowServices status)
        {
            _owner = owner;
            Lease = lease;
            ProgressScope = progressScope;
            CancellationRegistration = cancellationRegistration;
            // Completion and cancellation retain terminal status until another operation supersedes this identity.
            _status = status.WithStatusAuthority(() => !owner._disposed &&
                ReferenceEquals(owner._latestStatusOperation, this), CancellationToken.None);
        }

        internal OperationCoordinator.OperationLease Lease { get; }
        internal IGlobalProgressScope ProgressScope { get; }
        internal CancellationTokenRegistration CancellationRegistration { get; }

        public CancellationToken Token => Lease.Token;

        public bool TryApply(Action mutation) => Lease.TryApply(mutation);

        public void Report(int current, int total) =>
            Lease.TryApply(() => ProgressScope.Report(current, total));

        public bool SetProgress(double value, Action? additionalMutation = null) =>
            _owner.SetProgress(this, value, additionalMutation);

        public void SetStatus(string status) =>
            Lease.TryApply(() => _status.SetStatus(status));

        /// <summary>
        ///     Publishes a successful terminal status only if cancellation has
        ///     not already won. The ownership and token check share the same
        ///     coordinator mutation, closing the final check-to-publish race.
        /// </summary>
        public bool TrySetSuccessStatus(string status)
            => Lease.TryApplyUnlessCancellationRequested(() => _status.SetStatus(status));

        public void Complete()
        {
            if (Interlocked.Exchange(ref _completionStarted, 1) == 0)
            {
                _owner.Complete(this);
            }
        }
    }
}
