using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Adapts audio row policies to Shared export presentation and drains work before source retirement.</summary>
/// <remarks>Entry points run on the pane's UI thread; dispatcher callbacks publish only for the current job.</remarks>
internal sealed class AudioConverterTabConversionController : IAsyncDisposable
{
    private ExportJobPresenter<AudioConverterTabConversionInput, AudioConvertResult>? _presenter;
    private LocalizationController? _localization;
    private TextBlock? _exportStatus;
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No audio conversion action owns input retirement.",
        "The audio conversion action has already drained.",
        "Audio conversion input preparation failed.",
        "Audio conversion and input retirement failed.",
        "Audio conversion cleanup reporting failed.",
        "Audio conversion input retirement failed again.",
        "Audio conversion input retirement failed.");
    private readonly RetainedWorkflowOperation _workflow;
    // This is the shared owner's exact task, retained only for existing status and native presentation guards.
    private Task _actionTask = Task.CompletedTask;
    private Task? _presentedAction;
    private Task? _latestStatusAction;
    private ScopedWindowWorkflowServices? _latestActionStatus;
    private bool _cancellationRequested;
    private bool _disposed;
    private bool _presenterDrainObserved;
    private Task? _disposal;

    /// <summary>Borrows existing presenter cancellation while Shared owns action admission and exact source retirement.</summary>
    internal AudioConverterTabConversionController()
    {
        _workflow = RetainedWorkflowOperation.CreateBatchProjected(AudioSourceInput.GetRetirement, static () => { },
            static error => ExceptionDispatchInfo.Capture(error).Throw(), CancelCurrent, Messages);
    }

    /// <summary>Borrows the retained pane controls and its existing window localization owner once.</summary>
    /// <param name="localization">The same window controller used by the Audio browser.</param>
    /// <param name="progress">The existing batch progress bar.</param>
    /// <param name="status">The retained, wrapping local export status field.</param>
    /// <param name="cancel">The existing cancellation button; its handler still drains the complete action.</param>
    /// <exception cref="ArgumentNullException">A required borrowed dependency is null.</exception>
    /// <exception cref="ObjectDisposedException">The controller has begun retirement.</exception>
    /// <exception cref="InvalidOperationException">An initialized pane is rebound to a different window.</exception>
    internal void Initialize(LocalizationController localization, ProgressBar progress, TextBlock status, Button cancel)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(cancel);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_presenter is not null)
        {
            if (!ReferenceEquals(_localization, localization))
            {
                throw new InvalidOperationException("The audio export presenter belongs to its original window.");
            }
            return;
        }
        _presenter = new ExportJobPresenter<AudioConverterTabConversionInput, AudioConvertResult>(
            new AudioConverterTabConversionOperation(), progress, status, cancel, localization,
            static result => result.Success && !result.Skipped);
        _localization = localization;
        _exportStatus = status;
    }

    /// <summary>Gets the active admitted job's status scope before cancellation can drain or replace its action task.</summary>
    public ScopedWindowWorkflowServices? CurrentActionStatus => _actionTask.IsCompleted
        ? null : GetStatusForAction(_actionTask);

    /// <summary>Observes the scope for an exact admitted action without transferring its job or source ownership.</summary>
    /// <param name="actionTask">The task returned by conversion admission, including a reused active action.</param>
    /// <returns>The matching retained job scope, or null when the task did not admit or no longer identifies the latest job.</returns>
    /// <exception cref="ArgumentNullException">The action task is null.</exception>
    public ScopedWindowWorkflowServices? GetStatusForAction(Task actionTask)
    {
        ArgumentNullException.ThrowIfNull(actionTask);
        return ReferenceEquals(_latestStatusAction, actionTask) ? _latestActionStatus : null;
    }

    /// <summary>Publishes retirement before cancellation callbacks can reenter, retaining failed input cleanup for retry.</summary>
    /// <returns>The shared current attempt; later attempts do not replay a drained presenter's historical failure.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is null || _disposal.IsFaulted || _disposal.IsCanceled)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposal = completion.Task;
            _disposed = true;
            _cancellationRequested = true;
            _ = CompleteDisposalAsync(completion);
        }
        return new ValueTask(_disposal);
    }

    /// <summary>Observes presenter shutdown once while Shared retries only unfinished input ownership.</summary>
    /// <param name="completion">The retirement marker published before any cancellation or release callback.</param>
    /// <returns>Completion after independent drains settle and their original failures reach the caller.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try
        {
            var retirement = _workflow.DisposeAsync().AsTask();
            List<Exception> failures = [];
            if (!_presenterDrainObserved)
            {
                try
                {
                    if (_presenter is not null)
                    {
                        await _presenter.DisposeAsync();
                    }
                }
                catch (Exception error) { failures.Add(error); }
                finally
                {
                    // The retained presenter task settles only after processing and cancellation callbacks drain.
                    _presenterDrainObserved = true;
                }
            }
            try { await retirement; }
            catch (Exception error) { failures.Add(error); }
            ThrowRetirementFailures(failures);
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Requests cancellation without releasing resources still used by the conversion worker.</summary>
    /// <remarks>Source owners must await <see cref="CancelAndDrainAsync"/> before releasing archive or decoder state.</remarks>
    internal void CancelCurrent()
    {
        // Also fence a reentrant request during UI setup, before Shared job admission.
        _cancellationRequested = true;
        _presenter?.Cancel();
    }

    /// <summary>Cancels exactly the admitted job and waits for its complete execution and cleanup.</summary>
    /// <returns>The captured job's terminal state after explicit input retirement retries.</returns>
    public Task CancelAndDrainAsync() => _workflow.CancelAndDrainAsync();

    /// <summary>Preserves one original failure or reports independent action and retirement failures together.</summary>
    /// <param name="failures">The observed failures in execution and retirement order.</param>
    private static void ThrowRetirementFailures(List<Exception> failures)
    {
        var distinct = failures.Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
        if (distinct.Length == 1)
        {
            ExceptionDispatchInfo.Capture(distinct[0]).Throw();
        }
        if (distinct.Length > 1)
        {
            throw new AggregateException("Audio conversion input retirement failed.", distinct);
        }
    }

    /// <summary>Clears only obsolete inline presentation while the existing cancellation path drains its work.</summary>
    /// <remarks>
    ///     Source reset calls this after requesting cancellation. Confirmed rows and the admitted global status
    ///     retain their original accounting; queued Shared captions and the old terminal bar cannot reappear.
    /// </remarks>
    internal void ClearPresentation()
    {
        _presentedAction = null;
        try
        {
            _presenter?.ClearPresentation();
        }
        finally
        {
            if (!_disposed && _presentedAction is null && _exportStatus is not null)
            {
                _exportStatus.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>Captures the selected batch and starts one conversion with retained output options.</summary>
    /// <param name="parentFiles">The original selected rows, independent of later filtering or preview selection.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="vabSampleRate">The requested VAB sample rate.</param>
    /// <param name="presentation">The captured native dispatcher and pane status scope narrowed on actual job admission.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversionProgress">The native progress display.</param>
    /// <param name="source">The exact admitted source, retained independently until failed inputs can retire.</param>
    /// <param name="sourceCatalog">The complete original ordered parent catalog for naming and input protection;
    /// null preserves the legacy selected-row catalog. Every selected row must be present by reference.</param>
    /// <returns>The complete job task; repeated activation observes an existing job without overlapping writes.</returns>
    /// <exception cref="ArgumentException">A selected row is absent from the supplied complete source catalog.</exception>
    public Task ConvertAsync(
        IReadOnlyList<AudioFileEntry> parentFiles,
        string outputDir,
        int vabSampleRate,
        (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton,
        Button cancelButton,
        ProgressBar conversionProgress,
        ExploreSourceLifetime source,
        IReadOnlyList<AudioFileEntry>? sourceCatalog = null)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        if (!_actionTask.IsCompleted)
        {
            return _actionTask;
        }
        if (parentFiles.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return Task.CompletedTask;
        }
        if (_presenter is null)
        {
            throw new InvalidOperationException("Initialize the audio export presenter before conversion.");
        }

        var entries = parentFiles.ToArray();
        var catalog = sourceCatalog?.ToArray() ?? entries;
        var outputStems = PlanOutputStems(entries, catalog);
        var midiOptions = MidiRenderOptions.FromSettings();
        Task? actionTask = null;
        ScopedWindowWorkflowServices? actionStatus = null;
        return _workflow.RunTrackedAsync(source.AcquireLease,
            () => RunOwnedAsync(actionTask!, entries, catalog, outputStems, outputDir, vabSampleRate, midiOptions,
                (presentation.Dispatcher, actionStatus!), convertButton, cancelButton, conversionProgress,
                _workflow.CaptureInputFailure()), task =>
            {
                actionTask = task;
                _actionTask = task;
                _presentedAction = task;
                _latestStatusAction = task;
                actionStatus = presentation.Status.WithStatusAuthority(
                    () => !_disposed && ReferenceEquals(_latestStatusAction, task), CancellationToken.None);
                _latestActionStatus = actionStatus;
                _cancellationRequested = false;
            });
    }

    /// <summary>Retains Convert All collision names when a checked subset is exported.</summary>
    /// <param name="entries">The frozen selected rows in conversion order.</param>
    /// <param name="sourceCatalog">The frozen complete original parent catalog, or the same selected snapshot for legacy callers.</param>
    /// <returns>Selected stems from the complete catalog plan, matched by exact parent reference.</returns>
    /// <exception cref="ArgumentException">A selected row is not part of the complete catalog.</exception>
    private static IReadOnlyList<string> PlanOutputStems(AudioFileEntry[] entries, AudioFileEntry[] sourceCatalog)
    {
        var stems = AudioOutputStemPlanner.Plan(sourceCatalog
            .Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath)).ToArray());
        if (ReferenceEquals(entries, sourceCatalog))
        {
            return stems;
        }

        Dictionary<AudioFileEntry, string> byReference = new(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < sourceCatalog.Length; index++)
        {
            byReference.TryAdd(sourceCatalog[index], stems[index]);
        }
        return entries.Select(entry => byReference.TryGetValue(entry, out var stem)
            ? stem
            : throw new ArgumentException("A selected audio row is absent from the complete source catalog.")).ToArray();
    }

    /// <summary>Adapts captured rows to Shared execution while the surrounding action retains their source.</summary>
    /// <param name="actionTask">The complete admitted action used to fence native presentation.</param>
    /// <param name="entries">The exact original ordered parent rows.</param>
    /// <param name="sourceCatalog">The frozen complete parent catalog used only to protect original inputs.</param>
    /// <param name="outputStems">Selected output stems from the frozen complete catalog's naming plan.</param>
    /// <param name="outputDir">The preflighted destination directory.</param>
    /// <param name="vabSampleRate">The captured VAB-only rate.</param>
    /// <param name="midiOptions">The captured MIDI rendering settings.</param>
    /// <param name="presentation">The original dispatcher and admitted status authority.</param>
    /// <param name="convertButton">The conversion control restored after execution.</param>
    /// <param name="cancelButton">The cancellation control hidden after execution.</param>
    /// <param name="conversionProgress">The original percentage display.</param>
    /// <param name="captureInputFailure">The shared owner's action-local receiver for original failures before normalization.</param>
    /// <returns>Completion after worker and original terminal presentation behavior.</returns>
    private async Task RunOwnedAsync(Task actionTask, AudioFileEntry[] entries, AudioFileEntry[] sourceCatalog,
        IReadOnlyList<string> outputStems, string outputDir, int vabSampleRate,
        MidiRenderOptions midiOptions, (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton, Button cancelButton, ProgressBar conversionProgress, Action<Exception> captureInputFailure)
    {
        var dispatcher = presentation.Dispatcher;
        var status = presentation.Status;
        OperationJobResult<AudioConverterTabConversionInput, AudioConvertResult>? result = null;
        var totalFiles = entries.Length;
        var stopwatch = Stopwatch.StartNew();
        var completedNormally = false;
        var presenter = _presenter
            ?? throw new InvalidOperationException("Initialize the audio export presenter before conversion.");

        try
        {
            foreach (var file in entries)
            {
                file.SampleCount = 0;
                file.Status = ExtractionStatus.Pending;
            }
            ApplyPresentation(actionTask, () => convertButton.Visibility = Visibility.Collapsed);
            ApplyPresentation(actionTask, () => cancelButton.Visibility = Visibility.Visible);
            ApplyPresentation(actionTask, () => conversionProgress.Visibility = Visibility.Visible);
            ApplyPresentation(actionTask, () => conversionProgress.Maximum = 100);
            ApplyPresentation(actionTask, () => conversionProgress.Value = 0);
            ApplyPresentation(actionTask, () => _exportStatus!.Visibility = Visibility.Visible);
            using var scope = status.BeginProgressResource("Progress.AudioConverting");
            if (_disposed || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatusResource("Status.AudioConversionCanceled"));
                return;
            }

            var batch = new AudioConverterTabConversionBatch(entries, outputDir, vabSampleRate, midiOptions, outputStems,
                captureInputFailure) { SourceCatalog = sourceCatalog };
            var inputs = entries.Select((entry, index) => new AudioConverterTabConversionInput(batch, index, () =>
                dispatcher.TryEnqueue(() => ApplyProgress(actionTask,
                    () => entry.Status = ExtractionStatus.Processing))));
            var request = new SequentialOperationRequest<AudioConverterTabConversionInput, AudioConvertResult>(inputs,
                completed: item =>
                {
                    var processed = item.Index + 1;
                    scope.Report(processed, totalFiles);
                    dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () =>
                    {
                        ApplyResult(item.Input.Entry, item.Result);
                    }));
                });
            // The shared workflow retains the original source through worker and terminal presentation.
            // The presenter keeps its existing processing, output and cancellation policy.
            var presentationResult = await presenter.RunAsync(request, cancellationToken: CancellationToken.None);
            result = presentationResult.Operation;

            stopwatch.Stop();
            ThrowIfFailed(presentationResult);
            if (result.Outcome == OperationJobOutcome.Canceled || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatusResource("Status.AudioConversionCanceled"));
            }
            else
            {
                completedNormally = true;
                ApplyTerminal(actionTask, () =>
                {
                    status.SetStatusResource("Status.AudioConversionCompleted",
                        result.Results.Count, stopwatch.Elapsed.TotalSeconds);
                });
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            captureInputFailure(ex);
            Trace.TraceError("Audio conversion failed: {0}", ex);
            if (!_cancellationRequested)
            {
                ApplyTerminal(actionTask, () =>
                {
                    foreach (var entry in entries)
                    {
                        entry.Details = ex.Message;
                        entry.Status = ExtractionStatus.Error;
                    }
                    status.SetStatusResource("Status.AudioConversionFailed", ex.Message);
                });
            }
        }
        finally
        {
            ApplyTerminal(actionTask, () =>
            {
                if (ReferenceEquals(_presentedAction, actionTask))
                {
                    // Shared uses confirmed item counts and hides the bar at terminal publication.
                    // Audio retains its visible percentage unless source reset cleared this presentation.
                    var percentage = conversionProgress.Maximum > 0
                        ? conversionProgress.Value / conversionProgress.Maximum * 100 : 0;
                    ApplyPresentation(actionTask, () => conversionProgress.Maximum = 100);
                    ApplyPresentation(actionTask, () => conversionProgress.Value = completedNormally ? 100 : percentage);
                    ApplyPresentation(actionTask, () => conversionProgress.Visibility = Visibility.Visible);
                }
                // Reconcile completed items even if their dispatcher callbacks have not run yet.
                if (result is not null)
                {
                    foreach (var item in result.Results)
                    {
                        ApplyResult(item.Input.Entry, item.Result);
                    }
                }
                ApplyTerminal(actionTask, () => cancelButton.Visibility = Visibility.Collapsed);
                ApplyTerminal(actionTask, () => convertButton.Visibility = Visibility.Visible);
            });
        }
    }

    /// <summary>Rejects each native display write after source clearing, replacement or shutdown, including callback reentry.</summary>
    /// <param name="actionTask">The exact conversion whose source display admitted this update.</param>
    /// <param name="mutation">One native property update, never a group of independently reentrant writes.</param>
    private void ApplyPresentation(Task actionTask, Action mutation)
    {
        if (!_disposed && ReferenceEquals(_presentedAction, actionTask))
        {
            mutation();
        }
    }

    /// <summary>Rejects queued progress after cancellation, worker retirement or a newer caller action.</summary>
    /// <param name="actionTask">The exact caller action that queued the update.</param>
    /// <param name="mutation">The original row or progress update.</param>
    private void ApplyProgress(Task actionTask, Action mutation)
    {
        if (!_cancellationRequested && _presenter?.IsRunning == true && !actionTask.IsCompleted)
        {
            ApplyTerminal(actionTask, mutation);
        }
    }

    /// <summary>Allows final reconciliation after cancellation while rejecting retired or replaced presentation.</summary>
    /// <param name="actionTask">The exact complete action that owns these controls.</param>
    /// <param name="mutation">The existing terminal row or control update.</param>
    private void ApplyTerminal(Task actionTask, Action mutation)
    {
        if (!_disposed && ReferenceEquals(_actionTask, actionTask))
        {
            mutation();
        }
    }

    /// <summary>Preserves the application's existing result-to-row policy for both progress and terminal replay.</summary>
    /// <param name="entry">The original captured parent row.</param>
    /// <param name="result">The unchanged per-input decoder result retained by Shared accounting.</param>
    private static void ApplyResult(AudioFileEntry entry, AudioConvertResult result)
    {
        entry.SampleCount = result.SamplesWritten;
        entry.Details = result.ErrorMessage ?? result.Notice;
        entry.Status = (result.Skipped, result.Success) switch
        {
            (true, _) => ExtractionStatus.Skipped,
            (_, true) => ExtractionStatus.Done,
            _ => ExtractionStatus.Error
        };
    }

    /// <summary>Preserves execution failures and surfaces independent cancellation, cleanup and presentation failures.</summary>
    /// <param name="presentation">Unchanged terminal accounting and separately retained native display failures.</param>
    private static void ThrowIfFailed(
        ExportPresentationResult<AudioConverterTabConversionInput, AudioConvertResult> presentation)
    {
        // Keep Audio's existing distinction: execution I/O can become row errors, but retirement or
        // observer failures remain an aggregate observed by the pane's admitted job status boundary.
        var result = presentation.Operation;
        List<Exception> failures = [.. presentation.PresentationFailures, .. result.PresentationFailures];
        if (result.CancellationFailure is { } cancellationFailure)
        {
            failures.Add(cancellationFailure);
        }
        if (result.CleanupFailure is { } cleanupFailure)
        {
            failures.Add(cleanupFailure);
        }
        if (failures.Count > 0)
        {
            if (result.ExecutionFailure is { } executionFailure)
            {
                failures.Insert(0, executionFailure);
            }
            throw new AggregateException("Audio conversion job retirement failed.", failures);
        }
        if (result.ExecutionFailure is { } error)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    /// <summary>Requests user cancellation while keeping controls busy until decoding has actually stopped.</summary>
    /// <param name="convertButton">The existing conversion control, restored by the admitted job's cleanup.</param>
    /// <param name="cancelButton">The existing cancellation control, hidden by the admitted job's cleanup.</param>
    /// <returns>Completion after the exact admitted job finishes unwinding.</returns>
    public Task CancelAsync(Button convertButton, Button cancelButton) => CancelAndDrainAsync();
}
