using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Workflows;
using Microsoft.UI.Xaml;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.WinUI.Operations;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using NeversoftMultitool.Core;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Documents;
using Slfx77.Multitool.WinUI.Localization;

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
/// <param name="diagnosticsButton">Optional Models command showing copied conversion diagnostics.</param>
/// <param name="diagnosticsDetails">Optional retained Shared details view; no source or handler is stored in its document.</param>
/// <param name="diagnosticsPages">Optional native selector for bounded pages of complete copied diagnostics.</param>
internal sealed class MeshConverterTabOperationCoordinator(
    ProgressBar progressBar,
    TextBlock exportStatusText,
    Button convertButton,
    Button cancelButton,
    Func<ScopedWindowWorkflowServices> captureStatus,
    Button? diagnosticsButton = null,
    StructuredDetailsView? diagnosticsDetails = null,
    ComboBox? diagnosticsPages = null) : IDisposable
{
    /// <summary>Maximum warning lines rendered in one document, leaving ample room for its title and item heading.</summary>
    private const int DiagnosticsPageSize = 256;

    private readonly OperationCoordinator _operations = new();
    private List<(int Index, string Name, IReadOnlyList<string> Warnings, int Offset, int Count)> _diagnosticPages = [];
    private InspectionDomain? _diagnosticsDomain;
    private long _diagnosticsGeneration;
    private bool _updatingDiagnosticsPages;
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
        ApplyActive(operation, () =>
        {
            _diagnosticPages = [];
            _diagnosticsDomain = null;
            _diagnosticsGeneration = 0;
        });
        ApplyActive(operation, () => diagnosticsButton?.Flyout?.Hide());
        ApplyActive(operation, () => diagnosticsDetails?.Clear());
        ApplyActive(operation, () => diagnosticsPages?.Items.Clear());
        ApplyActive(operation, () =>
        {
            if (diagnosticsPages is not null) { diagnosticsPages.Visibility = Visibility.Collapsed; }
        });
        ApplyActive(operation, () =>
        {
            if (diagnosticsButton is not null) { diagnosticsButton.Visibility = Visibility.Collapsed; }
        });
        ApplyActive(operation, () =>
        {
            if (diagnosticsDetails is not null) { Localization.SetContext(diagnosticsDetails, status.Localization); }
        });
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
        _diagnosticPages = [];
        _diagnosticsDomain = null;
        List<Exception> failures = [];
        try { diagnosticsButton?.Flyout?.Hide(); }
        catch (Exception failure) { failures.Add(failure); }
        try { diagnosticsDetails?.Clear(); }
        catch (Exception failure) { failures.Add(failure); }
        try
        {
            if (diagnosticsButton is not null) { diagnosticsButton.Visibility = Visibility.Collapsed; }
        }
        catch (Exception failure) { failures.Add(failure); }
        try
        {
            if (diagnosticsDetails is not null) { Localization.SetContext(diagnosticsDetails, null); }
        }
        catch (Exception failure) { failures.Add(failure); }
        try { diagnosticsDetails?.Dispose(); }
        catch (Exception failure) { failures.Add(failure); }
        try { diagnosticsPages?.Items.Clear(); }
        catch (Exception failure) { failures.Add(failure); }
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

    /// <summary>Shows complete copied per-item diagnostics only under the original operation's presentation authority.</summary>
    /// <param name="operation">The original drained operation, still active before completion.</param>
    /// <param name="items">Captured input ordinals, display paths and immutable warning snapshots.</param>
    /// <remarks>The nonnavigable job-local domain retains only opaque markers and strings, never sources or processing owners.</remarks>
    private void ReportDiagnostics(Operation operation,
        IEnumerable<(int Index, string Name, IReadOnlyList<string> Warnings)> items)
    {
        if (diagnosticsDetails is null || diagnosticsButton is null || !IsLatest(operation))
        {
            return;
        }
        var pages = new List<(int Index, string Name, IReadOnlyList<string> Warnings, int Offset, int Count)>();
        foreach (var item in items)
        {
            if (item.Warnings.Count == 0) { continue; }
            var warnings = Array.AsReadOnly(item.Warnings.ToArray());
            var offset = 0;
            while (offset < warnings.Count)
            {
                var count = Math.Min(DiagnosticsPageSize, warnings.Count - offset);
                pages.Add((item.Index, item.Name, warnings, offset, count));
                offset += count;
            }
        }
        if (pages.Count == 0)
        {
            return;
        }
        var domain = new InspectionDomain(new object(), operation.Lease.Generation, new object(), new object(), new object(), 0);
        ApplyActive(operation, () => PopulateDiagnosticsPages(operation, pages, domain));
        ApplyActive(operation, () => diagnosticsButton.Visibility = Visibility.Visible);
    }

    /// <summary>Publishes localized native page choices under the already admitted job generation.</summary>
    /// <param name="operation">The drained job whose lease still owns terminal presentation.</param>
    /// <param name="pages">Copied scalar identities and immutable warning arrays, never source or worker owners.</param>
    /// <param name="domain">The nonnavigable job-local identity used only by the bounded details document.</param>
    /// <remarks>Selection callbacks are suppressed while choices change; native reentry rechecks the original job.</remarks>
    private void PopulateDiagnosticsPages(Operation operation,
        List<(int Index, string Name, IReadOnlyList<string> Warnings, int Offset, int Count)> pages, InspectionDomain domain)
    {
        _diagnosticPages = pages;
        _diagnosticsDomain = domain;
        _diagnosticsGeneration = operation.Lease.Generation;
        _updatingDiagnosticsPages = true;
        try
        {
            if (diagnosticsPages is not null)
            {
                diagnosticsPages.Items.Clear();
                for (var index = 0; index < pages.Count; index++)
                {
                    if (!IsLatest(operation) || !ReferenceEquals(_diagnosticPages, pages)) { return; }
                    var page = pages[index];
                    var choice = new ComboBoxItem();
                    AutomationProperties.SetAutomationId(choice, "Models.Export.Diagnostics.Page." +
                        index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    operation.Localization.BindChoice(choice, "MeshExport.DiagnosticsPage", page.Index + 1,
                        page.Name, page.Offset / DiagnosticsPageSize + 1,
                        (page.Warnings.Count - 1) / DiagnosticsPageSize + 1);
                    diagnosticsPages.Items.Add(choice);
                }
                if (!IsLatest(operation) || !ReferenceEquals(_diagnosticPages, pages)) { return; }
                diagnosticsPages.Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                diagnosticsPages.SelectedIndex = 0;
            }
        }
        finally
        {
            _updatingDiagnosticsPages = false;
        }
        if (IsLatest(operation) && ReferenceEquals(_diagnosticPages, pages)) { SelectDiagnosticsPage(); }
    }

    /// <summary>Builds only the selected bounded document while retaining every other copied warning for later access.</summary>
    /// <remarks>Use on the UI thread. Completed-job diagnostics remain readable until a newer job or disposal replaces them.</remarks>
    internal void SelectDiagnosticsPage()
    {
        var operation = _latestStatusOperation;
        if (_updatingDiagnosticsPages || operation is null || !IsLatest(operation) ||
            operation.Lease.Generation != _diagnosticsGeneration || _diagnosticsDomain is null || diagnosticsDetails is null)
        {
            return;
        }
        var index = diagnosticsPages?.SelectedIndex ?? 0;
        if ((uint)index >= (uint)_diagnosticPages.Count) { return; }
        var page = _diagnosticPages[index];
        var lines = new List<DocumentText>(page.Count);
        for (var offset = 0; offset < page.Count; offset++)
        {
            lines.Add(DocumentText.Raw(page.Warnings[page.Offset + offset]));
        }
        var section = new DocumentSection(DocumentText.Resource("MeshExport.DiagnosticsItem", page.Index + 1, page.Name),
            [], lines);
        var document = new StructuredDocument(_diagnosticsDomain, DocumentText.Resource("MeshExport.DiagnosticsTitle"),
            sections: [section]);
        if (IsLatest(operation) && operation.Lease.Generation == _diagnosticsGeneration)
        {
            diagnosticsDetails.SetDocument(document, sourceCancellation: CancellationToken.None);
        }
    }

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
        /// <summary>The existing window localization controller used only for retained native captions.</summary>
        internal LocalizationController Localization => _status.Localization;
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

        /// <summary>Reports copied terminal diagnostics before completing this original operation generation.</summary>
        /// <param name="items">Input ordinals, display paths and confirmed immutable warning snapshots after worker drainage.</param>
        internal void ReportDiagnostics(IEnumerable<(int Index, string Name, IReadOnlyList<string> Warnings)> items) =>
            _owner.ReportDiagnostics(this, items);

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
