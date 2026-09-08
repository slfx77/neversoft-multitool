using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;

namespace NeversoftMultitool;

/// <summary>
///     One owner for the Mesh tab's shared progress, Convert, and Cancel surface.
///     Batch/render work and animated exports use the same generation stream so
///     callbacks from either controller cannot overwrite a newer operation.
/// </summary>
internal sealed class MeshConverterTabOperationCoordinator(
    ProgressBar progressBar,
    Button convertButton,
    Button cancelButton) : IDisposable
{
    private readonly OperationCoordinator _operations = new();

    public Operation Begin(string label, bool indeterminate = false)
    {
        var lease = _operations.Begin();
        var progressScope = GlobalProgress.Begin(label, indeterminate);
        var cancellationRegistration = lease.Token.Register(progressScope.Dispose);
        var operation = new Operation(this, lease, progressScope, cancellationRegistration);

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
        var cancelled = _operations.CancelCurrent();
        if (cancelled == null)
        {
            return false;
        }

        cancelled.TryApply(() => MainWindow.Instance?.SetStatus("Operation cancelled"));
        return true;
    }

    public void Dispose() => _operations.Dispose();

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

        internal Operation(
            MeshConverterTabOperationCoordinator owner,
            OperationCoordinator.OperationLease lease,
            IGlobalProgressScope progressScope,
            CancellationTokenRegistration cancellationRegistration)
        {
            _owner = owner;
            Lease = lease;
            ProgressScope = progressScope;
            CancellationRegistration = cancellationRegistration;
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
            Lease.TryApply(() => MainWindow.Instance?.SetStatus(status));

        /// <summary>
        ///     Publishes a successful terminal status only if cancellation has
        ///     not already won. The ownership and token check share the same
        ///     coordinator mutation, closing the final check-to-publish race.
        /// </summary>
        public bool TrySetSuccessStatus(string status)
            => Lease.TryApplyUnlessCancellationRequested(() => MainWindow.Instance?.SetStatus(status));

        public void Complete()
        {
            if (Interlocked.Exchange(ref _completionStarted, 1) == 0)
            {
                _owner.Complete(this);
            }
        }
    }
}
