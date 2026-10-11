using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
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
    private readonly List<MediaInputOwner> _failedInputOwners = [];
    // Shared owns processing and accounting. This task encloses the caller's UI setup and terminal
    // reconciliation as well, so the pane retains its existing source leases until both have drained.
    private Task _actionTask = Task.CompletedTask;
    private Task? _presentedAction;
    private Task? _latestStatusAction;
    private ScopedWindowWorkflowServices? _latestActionStatus;
    private bool _cancellationRequested;
    private bool _disposed;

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

    /// <summary>Closes admission, cancels the current job and waits for decoder work and cleanup.</summary>
    /// <returns>Completion after the captured job and all retained input retirement attempts have drained.</returns>
    public async ValueTask DisposeAsync()
    {
        var actionTask = _actionTask;
        _disposed = true;
        _cancellationRequested = true;
        List<Exception> failures = [];
        try
        {
            if (_presenter is not null)
            {
                await _presenter.DisposeAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try { await DrainCapturedActionAsync(actionTask); }
        catch (Exception error) { failures.Add(error); }
        await RetryFailedInputsAsync(failures);
        ThrowRetirementFailures(failures);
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
    public async Task CancelAndDrainAsync()
    {
        var actionTask = _actionTask;
        List<Exception> failures = [];
        try
        {
            CancelCurrent();
        }
        catch (Exception error) { failures.Add(error); }
        try { await DrainCapturedActionAsync(actionTask); }
        catch (Exception error) { failures.Add(error); }
        await RetryFailedInputsAsync(failures);
        ThrowRetirementFailures(failures);
    }

    /// <summary>Retries ordered failed inputs only after the captured worker has stopped publishing owners.</summary>
    /// <param name="failures">Existing action failures, followed by independent retirement failures.</param>
    /// <returns>Completion after every currently retained owner has had one retry.</returns>
    private async Task RetryFailedInputsAsync(List<Exception> failures)
    {
        foreach (var owner in _failedInputOwners.ToArray())
        {
            try
            {
                await owner.DisposeAsync();
                _failedInputOwners.Remove(owner);
            }
            catch (Exception error) { failures.Add(error); }
        }
    }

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

    /// <summary>Drains terminal UI work without leaving an old action failure attached to future source resets.</summary>
    /// <param name="actionTask">The complete caller continuation captured before cancellation or disposal.</param>
    /// <returns>The original terminal state; later resets can retry source cleanup independently.</returns>
    private async Task DrainCapturedActionAsync(Task actionTask)
    {
        try
        {
            await actionTask;
        }
        finally
        {
            if (ReferenceEquals(_actionTask, actionTask) && actionTask.IsCompleted)
            {
                _actionTask = Task.CompletedTask;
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
    /// <returns>The complete job task; repeated activation observes an existing job without overlapping writes.</returns>
    public Task ConvertAsync(
        IReadOnlyList<AudioFileEntry> parentFiles,
        string outputDir,
        int vabSampleRate,
        (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton,
        Button cancelButton,
        ProgressBar conversionProgress,
        ExploreSourceLifetime source)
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
        var midiOptions = MidiRenderOptions.FromSettings();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _actionTask = completion.Task;
        _presentedAction = completion.Task;
        _latestStatusAction = completion.Task;
        _latestActionStatus = presentation.Status.WithStatusAuthority(
            () => !_disposed && ReferenceEquals(_latestStatusAction, completion.Task), CancellationToken.None);
        _cancellationRequested = false;
        _ = FinishAsync(RunAsync(completion.Task, entries, outputDir, vabSampleRate, midiOptions,
            (presentation.Dispatcher, _latestActionStatus),
            convertButton, cancelButton, conversionProgress, source), completion);
        return completion.Task;
    }

    /// <summary>Transfers execution's terminal state to the task published before row callbacks can reenter.</summary>
    /// <param name="execution">The complete conversion and its resource cleanup.</param>
    /// <param name="completion">The completion owner already exposed to cancellation and shutdown.</param>
    /// <returns>Completion after the worker result or original failure has been observed.</returns>
    private static async Task FinishAsync(Task execution, TaskCompletionSource completion)
    {
        try
        {
            await execution.ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    /// <summary>Retains the admitted source before UI callbacks and keeps failed inputs ahead of its lease.</summary>
    /// <param name="actionTask">The full caller continuation published before row notifications can reenter.</param>
    /// <param name="entries">The captured original rows.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="vabSampleRate">The captured VAB sample rate.</param>
    /// <param name="midiOptions">The captured MIDI rendering settings.</param>
    /// <param name="presentation">The original native dispatcher and admitted job authority retained through terminal publication.</param>
    /// <param name="convertButton">The conversion control restored after the worker stops.</param>
    /// <param name="cancelButton">The cancellation control hidden after the worker stops.</param>
    /// <param name="conversionProgress">The native batch progress display.</param>
    /// <param name="source">The original source captured by the pane before conversion admission.</param>
    /// <returns>Completion after converters and terminal cleanup have finished.</returns>
    private async Task RunAsync(Task actionTask, AudioFileEntry[] entries, string outputDir, int vabSampleRate,
        MidiRenderOptions midiOptions, (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation, Button convertButton,
        Button cancelButton, ProgressBar conversionProgress, ExploreSourceLifetime source)
    {
        var sourceLease = source.AcquireLease();
        List<IAsyncDisposable> failedInputs = [];
        List<Exception> failures = [];
        try
        {
            await RunOwnedAsync(actionTask, entries, outputDir, vabSampleRate, midiOptions, presentation,
                convertButton, cancelButton, conversionProgress, failedInputs);
        }
        catch (Exception error) { failures.Add(error); }

        // RunOwnedAsync includes worker and terminal presentation drainage. Only its sequential
        // worker writes failedInputs, so no UI state or rebound source is touched by its callback.
        var owner = new MediaInputOwner([.. failedInputs, sourceLease]);
        if (failedInputs.Count > 0)
        {
            // These resources already failed cleanup. Keep them for explicit cancel/reset/shutdown retry.
            _failedInputOwners.Add(owner);
        }
        else
        {
            try { await owner.DisposeAsync(); }
            catch (Exception error)
            {
                _failedInputOwners.Add(owner);
                failures.Add(error);
            }
        }
        ThrowRetirementFailures(failures);
    }

    /// <summary>Adapts captured rows to Shared execution while the surrounding action retains their source.</summary>
    /// <param name="actionTask">The complete admitted action used to fence native presentation.</param>
    /// <param name="entries">The exact original ordered parent rows.</param>
    /// <param name="outputDir">The preflighted destination directory.</param>
    /// <param name="vabSampleRate">The captured VAB-only rate.</param>
    /// <param name="midiOptions">The captured MIDI rendering settings.</param>
    /// <param name="presentation">The original dispatcher and admitted status authority.</param>
    /// <param name="convertButton">The conversion control restored after execution.</param>
    /// <param name="cancelButton">The cancellation control hidden after execution.</param>
    /// <param name="conversionProgress">The original percentage display.</param>
    /// <param name="failedInputs">The action-local list written only by the sequential worker before it drains.</param>
    /// <returns>Completion after worker and original terminal presentation behavior.</returns>
    private async Task RunOwnedAsync(Task actionTask, AudioFileEntry[] entries, string outputDir, int vabSampleRate,
        MidiRenderOptions midiOptions, (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton, Button cancelButton, ProgressBar conversionProgress, List<IAsyncDisposable> failedInputs)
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
            using var scope = GlobalProgress.Begin("Converting audio files");
            var outputStems = AudioOutputStemPlanner.Plan(entries
                .Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath)).ToArray());

            if (_disposed || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatus(
                    "Conversion cancelled; completed outputs were retained."));
                return;
            }

            var batch = new AudioConverterTabConversionBatch(entries, outputDir, vabSampleRate, midiOptions, outputStems,
                failedInputs.Add);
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
            // The pane already retains original sources until this complete action drains. No owner
            // transfers to Shared, and a source reset continues to cancel this conversion policy.
            var presentationResult = await presenter.RunAsync(request, cancellationToken: CancellationToken.None);
            result = presentationResult.Operation;

            stopwatch.Stop();
            ThrowIfFailed(presentationResult);
            if (result.Outcome == OperationJobOutcome.Canceled || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatus(
                    "Conversion cancelled; completed outputs were retained."));
            }
            else
            {
                completedNormally = true;
                ApplyTerminal(actionTask, () =>
                {
                    status.SetStatus(
                        $"Converted {result.Results.Count} files in {stopwatch.Elapsed.TotalSeconds:F2}s");
                });
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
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
                    status.SetStatus($"Audio conversion failed: {ex.Message}");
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
