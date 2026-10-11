using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Workflows;
using Microsoft.UI.Xaml;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.WinUI.Operations;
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
/// <param name="exportStatusText">The retained localized caption for count-based export presentation.</param>
/// <param name="convertButton">The existing conversion command.</param>
/// <param name="cancelButton">The existing cancellation command.</param>
/// <param name="captureStatus">Returns the immutable scope captured at complete export-action admission.</param>
internal sealed class MeshConverterTabOperationCoordinator(
    ProgressBar progressBar,
    TextBlock exportStatusText,
    Button convertButton,
    Button cancelButton,
    Func<ScopedWindowWorkflowServices> captureStatus) : IDisposable
{
    private readonly OperationCoordinator _operations = new();
    private Operation? _latestStatusOperation;
    private NativeExportJobStatus? _exportStatus;
    private bool _disposed;

    /// <summary>Begins the existing operation and retains its status through completion until a successor replaces it.</summary>
    /// <param name="label">The original global-progress label.</param>
    /// <param name="indeterminate">Whether processing has not yet supplied a measurable total.</param>
    /// <param name="plannedExportCount">Captured input occurrences for Shared count presentation, or null for the existing render surface.</param>
    /// <returns>The existing cancellation/progress lease with immutable status authority.</returns>
    public Operation Begin(string label, bool indeterminate = false, int? plannedExportCount = null) =>
        BeginCore(DocumentText.Raw(label), indeterminate, plannedExportCount);

    /// <summary>Captures an immutable resource label before status capture or native callbacks, then uses the existing operation admission.</summary>
    /// <param name="key">The invariant catalog key for the original progress label.</param>
    /// <param name="indeterminate">Whether processing has not yet supplied a measurable total.</param>
    /// <param name="plannedExportCount">Captured input occurrences for Shared count presentation, or null for the existing render surface.</param>
    /// <param name="arguments">Immutable display values copied before any reentrant callback.</param>
    /// <returns>The existing cancellation/progress lease with immutable status authority and a live localized label.</returns>
    /// <exception cref="ArgumentException">The key or retained arguments cannot form an immutable resource expression.</exception>
    public Operation BeginResource(string key, bool indeterminate = false, int? plannedExportCount = null,
        params object?[] arguments) =>
        BeginCore(DocumentText.Resource(key, arguments), indeterminate, plannedExportCount);

    /// <summary>Admits raw and resource progress through the same captured status, display scope and operation lease.</summary>
    /// <param name="label">The already captured immutable label, resolved by the borrowed window progress owner.</param>
    /// <param name="indeterminate">Whether processing has not yet supplied a measurable total.</param>
    /// <param name="plannedExportCount">Captured input occurrences, or null for the existing render surface.</param>
    /// <returns>The original operation lease and its borrowed presentation authority.</returns>
    /// <exception cref="ObjectDisposedException">The coordinator has retired.</exception>
    /// <exception cref="ArgumentException">A counted export is indeterminate or has a negative count.</exception>
    /// <exception cref="NotSupportedException">The captured window does not supply operation progress.</exception>
    private Operation BeginCore(DocumentText label, bool indeterminate, int? plannedExportCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var status = captureStatus();
        if (plannedExportCount is { } count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (indeterminate)
            {
                throw new ArgumentException("A counted export must use determinate progress.", nameof(indeterminate));
            }
            _exportStatus ??= new NativeExportJobStatus(progressBar, exportStatusText, status.Localization);
        }
        var progressScope = status.BeginProgress(label, indeterminate);
        OperationCoordinator.OperationLease lease;
        try { lease = _operations.Begin(); }
        catch
        {
            progressScope.Dispose();
            throw;
        }
        var cancellationRegistration = lease.Token.Register(progressScope.Dispose);
        var operation = new Operation(this, lease, progressScope, cancellationRegistration, status, plannedExportCount);
        _latestStatusOperation = operation;

        // Each borrowed native write rechecks the original operation after possible control reentry.
        ApplyActive(operation, () => convertButton.Visibility = Visibility.Collapsed);
        ApplyActive(operation, () => cancelButton.Visibility = Visibility.Visible);
        ApplyActive(operation, () => progressBar.IsIndeterminate = indeterminate);
        if (plannedExportCount is { } planned)
        {
            ApplyActive(operation, () => operation.DisplayRevision = _exportStatus!.Begin(planned, operation.RecordPresentationFailure));
            ApplyActive(operation, () => exportStatusText.Visibility = Visibility.Visible);
        }
        else
        {
            ApplyActive(operation, () => _exportStatus?.Clear());
            ApplyActive(operation, () => exportStatusText.Visibility = Visibility.Collapsed);
            ApplyActive(operation, () => progressBar.Maximum = 100);
            ApplyActive(operation, () => progressBar.Value = 0);
            ApplyActive(operation, () => progressBar.Visibility = Visibility.Visible);
        }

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
            operation.SetStatusResource("Status.MeshOperationCanceled");
        }
        return true;
    }

    /// <summary>Closes admission, detaches borrowed presentation and always retires the original cancellation owner.</summary>
    /// <exception cref="AggregateException">Multiple retirement stages fail; their original errors remain retained.</exception>
    public void Dispose()
    {
        _disposed = true;
        List<Exception> failures = [];
        // Reusable Clear attempts every borrowed property and caption detachment before final disposal.
        try { _exportStatus?.Clear(); }
        catch (Exception failure) { failures.Add(failure); }
        try { _exportStatus?.Dispose(); }
        catch (Exception failure) { failures.Add(failure); }
        try { _operations.Dispose(); }
        catch (Exception failure) { failures.Add(failure); }
        if (failures.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        }
        if (failures.Count > 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(
                new AggregateException("Mesh export presentation retirement failed.", failures));
        }
    }

    /// <summary>Applies the original row mutation and updates percentage progress only for non-counted operations.</summary>
    /// <param name="operation">The original active lease that fences row and progress mutations.</param>
    /// <param name="value">The existing percentage value, ignored by Shared count-based presentation.</param>
    /// <param name="additionalMutation">The original optional row callback, applied before the progress update.</param>
    /// <returns>Whether the original lease admitted the mutation.</returns>
    private bool SetProgress(Operation operation, double value, Action? additionalMutation) =>
        operation.Lease.TryApply(() =>
        {
            additionalMutation?.Invoke();
            // Shared owns count-based progress; preserve the original independent row mutation.
            if (operation.PlannedExportCount is null && IsLatest(operation))
            {
                progressBar.Value = value;
            }
        });

    /// <summary>Retires the original ownership lease and then reports any captured native presentation failures.</summary>
    /// <param name="operation">The original cancellation and global-progress owner.</param>
    /// <param name="confirmedCount">Confirmed input occurrences after the converter and row reconciliation drain.</param>
    /// <param name="writtenCount">Occurrences with successful recorded outputs.</param>
    /// <param name="outcome">The original processing outcome, including cancellation precedence.</param>
    /// <param name="error">The original untranslated failure diagnostic.</param>
    private void Complete(Operation operation, int confirmedCount, int writtenCount, OperationJobOutcome outcome, string? error)
    {
        try { operation.ProgressScope.Dispose(); }
        catch (Exception failure) { operation.RecordPresentationFailure(failure); }
        try { operation.CancellationRegistration.Dispose(); }
        catch (Exception failure) { operation.RecordPresentationFailure(failure); }
        try
        {
            operation.Lease.Complete(() =>
            {
                if (operation.DisplayRevision is { } revision)
                {
                    var terminalOutcome = outcome;
                    if (operation.HasPresentationFailures)
                    {
                        terminalOutcome = OperationJobOutcome.Faulted;
                    }
                    else if (outcome != OperationJobOutcome.Faulted && operation.Lease.CancellationRequested)
                    {
                        terminalOutcome = OperationJobOutcome.Canceled;
                    }
                    try { _exportStatus!.Complete(revision, confirmedCount, writtenCount, terminalOutcome,
                        error ?? operation.FirstPresentationFailure?.Message); }
                    catch (Exception failure) { operation.RecordPresentationFailure(failure); }
                }
                ApplyTerminal(operation, () => cancelButton.Visibility = Visibility.Collapsed);
                ApplyTerminal(operation, () => convertButton.Visibility = Visibility.Visible);
                ApplyTerminal(operation, () => progressBar.IsIndeterminate = false);
                ApplyTerminal(operation, () => progressBar.Visibility = Visibility.Collapsed);
            });
        }
        catch (Exception failure) { operation.RecordPresentationFailure(failure); }
        operation.ThrowPresentationFailures();
    }

    /// <summary>Checks retained terminal identity after native property or localization reentry.</summary>
    /// <param name="operation">The original operation whose lease is already completing.</param>
    /// <returns>Whether this operation still owns terminal presentation.</returns>
    private bool IsLatest(Operation operation) => !_disposed && ReferenceEquals(_latestStatusOperation, operation);

    /// <summary>Retains native failures while the original lease fences each admission property mutation.</summary>
    /// <param name="operation">The admitted operation and its retained native-failure collector.</param>
    /// <param name="mutation">One borrowed native property write; no processing or resource ownership changes.</param>
    private static void ApplyActive(Operation operation, Action mutation)
    {
        try { operation.Lease.TryApply(mutation); }
        catch (Exception failure) { operation.RecordPresentationFailure(failure); }
    }

    /// <summary>Attempts each terminal control write only while its original owner remains latest.</summary>
    /// <param name="operation">The completing operation and its original native-failure collector.</param>
    /// <param name="mutation">One borrowed native control property write.</param>
    private void ApplyTerminal(Operation operation, Action mutation)
    {
        if (!IsLatest(operation))
        {
            return;
        }
        try { mutation(); }
        catch (Exception failure) { operation.RecordPresentationFailure(failure); }
    }

    internal sealed class Operation
    {
        private readonly MeshConverterTabOperationCoordinator _owner;
        private int _completionStarted;
        private readonly ScopedWindowWorkflowServices _status;
        private readonly List<Exception> _presentationFailures = [];

        internal Operation(
            MeshConverterTabOperationCoordinator owner,
            OperationCoordinator.OperationLease lease,
            WindowProgressScope progressScope,
            CancellationTokenRegistration cancellationRegistration,
            ScopedWindowWorkflowServices status,
            int? plannedExportCount)
        {
            _owner = owner;
            Lease = lease;
            ProgressScope = progressScope;
            CancellationRegistration = cancellationRegistration;
            PlannedExportCount = plannedExportCount;
            // Completion and cancellation retain terminal status until another operation supersedes this identity.
            _status = status.WithStatusAuthority(() => !owner._disposed &&
                ReferenceEquals(owner._latestStatusOperation, this), CancellationToken.None);
        }

        internal OperationCoordinator.OperationLease Lease { get; }
        internal WindowProgressScope ProgressScope { get; }
        internal CancellationTokenRegistration CancellationRegistration { get; }
        /// <summary>Gets captured occurrence units, or null for the original render presentation.</summary>
        internal int? PlannedExportCount { get; }
        /// <summary>Gets or sets only the borrowed Shared display revision; this never owns work.</summary>
        internal long? DisplayRevision { get; set; }
        /// <summary>Gets whether native control or original completion errors have been retained.</summary>
        internal bool HasPresentationFailures => _presentationFailures.Count > 0;
        /// <summary>Gets the first retained untranslated diagnostic for terminal native presentation.</summary>
        internal Exception? FirstPresentationFailure => _presentationFailures.FirstOrDefault();

        /// <summary>Retains original Shared native failures without changing processing ownership.</summary>
        /// <param name="failure">The native error reported on the owning UI thread.</param>
        internal void RecordPresentationFailure(Exception failure) => _presentationFailures.Add(failure);

        /// <summary>Preserves native and original completion failures after the operation has retired.</summary>
        /// <exception cref="AggregateException">One or more native presentation or completion errors remain.</exception>
        internal void ThrowPresentationFailures()
        {
            if (_presentationFailures.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_presentationFailures[0]);
            }
            if (_presentationFailures.Count > 0)
            {
                throw new AggregateException("Mesh export presentation failed.", _presentationFailures);
            }
        }

        public CancellationToken Token => Lease.Token;

        public bool TryApply(Action mutation) => Lease.TryApply(mutation);

        /// <summary>Reports the original global progress and, for counted exports, one coalesced Shared count.</summary>
        /// <param name="current">The existing cumulative number of confirmed input callbacks.</param>
        /// <param name="total">The original captured total used by global progress.</param>
        public void Report(int current, int total) =>
            Lease.TryApply(() =>
            {
                ProgressScope.Report(current, total);
                if (DisplayRevision is { } revision)
                {
                    _owner._exportStatus!.Report(revision, current);
                }
            });

        public bool SetProgress(double value, Action? additionalMutation = null) =>
            _owner.SetProgress(this, value, additionalMutation);

        public void SetStatus(string status) =>
            Lease.TryApply(() => _status.SetStatus(status));

        /// <summary>Retains a localized message under the original operation and captured terminal authority.</summary>
        /// <param name="key">The invariant resource key for the complete message.</param>
        /// <param name="arguments">Captured counts, paths or untranslated diagnostics retained for language changes.</param>
        public void SetStatusResource(string key, params object?[] arguments) =>
            Lease.TryApply(() => _status.SetStatusResource(key, arguments));

        /// <summary>
        ///     Publishes a successful terminal status only if cancellation has
        ///     not already won. The ownership and token check share the same
        ///     coordinator mutation, closing the final check-to-publish race.
        /// </summary>
        public bool TrySetSuccessStatus(string status)
            => Lease.TryApplyUnlessCancellationRequested(() => _status.SetStatus(status));

        /// <summary>Retains a localized success message only while the original operation still owns uncanceled publication.</summary>
        /// <param name="key">The invariant resource key for the complete terminal message.</param>
        /// <param name="arguments">Captured results retained for live formatting after processing completes.</param>
        /// <returns>Whether the original operation and cancellation guard admitted the message.</returns>
        public bool TrySetSuccessStatusResource(string key, params object?[] arguments)
            => Lease.TryApplyUnlessCancellationRequested(() => _status.SetStatusResource(key, arguments));

        /// <summary>Completes the existing non-counted render and animated-export ownership lease.</summary>
        public void Complete() => Complete(0, 0, OperationJobOutcome.Completed);

        /// <summary>Publishes confirmed export counts only after the original processing and row callbacks drain.</summary>
        /// <param name="confirmedCount">Recorded input occurrences, including per-item failures.</param>
        /// <param name="writtenCount">Recorded occurrences with successful output.</param>
        /// <param name="outcome">The original terminal processing state.</param>
        /// <param name="error">The existing diagnostic message, preserved as raw data.</param>
        public void Complete(int confirmedCount, int writtenCount, OperationJobOutcome outcome, string? error = null)
        {
            if (Interlocked.Exchange(ref _completionStarted, 1) == 0)
            {
                _owner.Complete(this, confirmedCount, writtenCount, outcome, error);
            }
        }
    }
}
