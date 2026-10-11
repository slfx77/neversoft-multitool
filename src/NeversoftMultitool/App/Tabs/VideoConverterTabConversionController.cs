using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Operations;

namespace NeversoftMultitool;

/// <summary>Owns the video pane's shared batch job, source lease and guarded native progress publication.</summary>
/// <remarks>Entry points run on the pane's UI thread. Archive entries must belong to the retained Explore source.</remarks>
internal sealed class VideoConverterTabConversionController : IDisposable, IAsyncDisposable
{
    private ExportJobPresenter<VideoConversionRequest, SfdConvertResult>? _jobs;
    private readonly HashSet<IAsyncDisposable> _failedInputOwners = [];
    // Shared owns processing, tokens and result accounting. This task also encloses caller-side
    // UI setup, terminal row reconciliation and retention of any failed source-release handle.
    private Task _actionTask = Task.CompletedTask;
    private Task? _latestStatusAction;
    private Task? _presentedAction;
    private ScopedWindowWorkflowServices? _latestActionStatus;
    private Task? _disposal;
    private bool _jobDrainObserved;
    private bool _disposed;
    private bool _cancellationRequested;

    /// <summary>Gets whether the complete admitted action still owns conversion and source cleanup.</summary>
    public bool IsRunning => !_actionTask.IsCompleted;

    /// <summary>Clears only the old source's inline display while its independently leased export keeps running.</summary>
    /// <remarks>Revokes custom terminal-bar restoration before Shared native clearing can reenter the pane.
    /// Original rows, global status authority, results and source ownership remain with the admitted action.</remarks>
    public void ClearPresentation()
    {
        _presentedAction = null;
        _jobs?.ClearPresentation();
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

    /// <summary>Stops publication and requests cancellation without disposing resources still used by the worker.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Closes admission, drains the complete action and retries retained failed source releases.</summary>
    /// <returns>The shared attempt; later calls retry failed cleanup without replaying completed processing.</returns>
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

    /// <summary>Observes asynchronous retirement for the synchronous compatibility entry point.</summary>
    /// <returns>Completion after shutdown diagnostics have been recorded.</returns>
    private async Task ObserveDisposalAsync()
    {
        try
        {
            await DisposeAsync();
        }
        catch (Exception error)
        {
            Trace.TraceError("Video conversion retirement failed: {0}", error);
        }
    }

    /// <summary>Reports drain errors before allowing later attempts to retry only the still-owned source handles.</summary>
    /// <param name="completion">The attempt published before cancellation or cleanup can reenter.</param>
    /// <returns>Completion after every retained input owner has received a release attempt.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        if (!_jobDrainObserved)
        {
            var actionTask = _actionTask;
            var jobs = _jobs?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            var drain = Task.WhenAll(jobs, actionTask);
            try
            {
                await drain;
            }
            catch (Exception error)
            {
                if (drain.Exception is { } aggregate)
                {
                    failures.AddRange(aggregate.InnerExceptions);
                }
                else
                {
                    failures.Add(error);
                }
            }
            finally
            {
                // The shared presenter reports cancellation/cleanup errors only after actual drainage.
                // Their handles are retained by the completed action; do not replay its historical fault.
                _jobDrainObserved = true;
                _actionTask = Task.CompletedTask;
            }
        }
        foreach (var owner in _failedInputOwners.ToArray())
        {
            try
            {
                await owner.DisposeAsync();
                _failedInputOwners.Remove(owner);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Video conversion retirement failed.", failures));
        }
    }

    /// <summary>Captures checked rows once and starts a job only after the prior job has finished unwinding.</summary>
    /// <param name="entries">The browser's original rows; later search or checks do not change the accepted job.</param>
    /// <param name="outputDir">The current destination, captured before execution.</param>
    /// <param name="presentation">The captured native dispatcher and pane status scope narrowed on actual job admission.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversion">The retained native batch progress and live-localized inline status controls.</param>
    /// <param name="snapshot">The actual Explore snapshot; null is supported only for standalone loose files.</param>
    /// <returns>The retained task; concurrent activation observes the existing job instead of duplicating output writes.</returns>
    public Task ConvertAsync(IReadOnlyList<SfdFileEntry> entries, string outputDir,
        (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton, Button cancelButton,
        (ProgressBar Progress, TextBlock Status) conversion, BrowserSnapshot? snapshot = null)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        if (!_actionTask.IsCompleted)
        {
            return _actionTask;
        }
        if (entries.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return Task.CompletedTask;
        }
        var items = entries.Where(static entry => entry.IsChecked).ToArray();
        if (items.Length == 0)
        {
            presentation.Status.SetStatusResource("Status.VideoConversionNoCheckedFiles");
            return Task.CompletedTask;
        }
        _jobs ??= new ExportJobPresenter<VideoConversionRequest, SfdConvertResult>(
            new VideoConverterTabConversionOperation(), conversion.Progress, conversion.Status, cancelButton,
            presentation.Status.Localization, static result => result.Success);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _actionTask = completion.Task;
        _latestStatusAction = completion.Task;
        _presentedAction = completion.Task;
        _latestActionStatus = presentation.Status.WithStatusAuthority(
            () => !_disposed && ReferenceEquals(_latestStatusAction, completion.Task), CancellationToken.None);
        _cancellationRequested = false;
        _ = FinishAsync(RunAsync(completion.Task, items, outputDir,
            (presentation.Dispatcher, _latestActionStatus), convertButton, cancelButton,
            conversion, snapshot), completion);
        return completion.Task;
    }

    /// <summary>Completes the task published before any row notification can reenter conversion or shutdown.</summary>
    /// <param name="execution">The owned execution, including source lease cleanup.</param>
    /// <param name="completion">The already-published completion owner observed by activation, cancellation and disposal.</param>
    /// <returns>Completion after transferring the original terminal state without leaving an unobserved worker failure.</returns>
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

    /// <summary>Requests cancellation and keeps the conversion controls busy until the worker has actually stopped.</summary>
    /// <returns>Completion of the current job's cancellation and cleanup.</returns>
    public Task CancelAsync()
    {
        _cancellationRequested = true;
        _jobs?.Cancel();
        return _actionTask;
    }

    /// <summary>Runs shared execution with immutable plans, inline observations and one independently retained source lease.</summary>
    /// <param name="actionTask">The complete caller continuation published before row notifications can reenter.</param>
    /// <param name="items">The accepted checked rows in stable source order.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="presentation">The original native dispatcher and status authority retained through terminal publication.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversion">The retained native batch progress and live-localized inline status controls.</param>
    /// <param name="snapshot">The actual source owner; its browsing token is not linked to this independent job.</param>
    /// <returns>Completion after the worker and all source ownership have ended.</returns>
    private async Task RunAsync(Task actionTask, SfdFileEntry[] items, string outputDir,
        (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton, Button cancelButton,
        (ProgressBar Progress, TextBlock Status) conversion, BrowserSnapshot? snapshot)
    {
        var dispatcher = presentation.Dispatcher;
        var status = presentation.Status;
        var jobs = _jobs ?? throw new InvalidOperationException("Video export presentation has not been admitted.");
        var conversionProgress = conversion.Progress;
        BrowserLease? sourceLease = null;
        var completedIndex = -1;
        OperationJobResult<VideoConversionRequest, SfdConvertResult>? result = null;
        List<Exception> failures = [];
        try
        {
            sourceLease = snapshot?.AcquireLease();
            foreach (var item in items)
            {
                if (item.Source is ArchiveAssetSource archiveEntry
                    && (snapshot?.Source is not ExploreArchiveSource owner || !owner.Owns(archiveEntry)))
                {
                    throw new InvalidOperationException("An archive conversion must retain the source that owns its entry.");
                }
            }
            foreach (var entry in items)
            {
                entry.Status = ExtractionStatus.Pending;
                entry.ConvertProgress = 0;
            }
            // Preparation can fail before presenter admission; retain the existing visible zero-progress state.
            ApplyPresentation(actionTask, () => convertButton.Visibility = Visibility.Collapsed);
            ApplyPresentation(actionTask, () => conversionProgress.Maximum = 100);
            ApplyPresentation(actionTask, () => conversionProgress.Value = 0);
            ApplyPresentation(actionTask, () => conversionProgress.Visibility = Visibility.Visible);
            using var scope = status.BeginProgressResource("Progress.VideoConverting");
            var stopwatch = Stopwatch.StartNew();
            var outputStems = VideoOutputStemPlanner.Plan(items.Select(static entry =>
                new VideoOutputStemInput(entry.FileName, entry.RelativePath)).ToArray());
            var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(
                items.Select((entry, index) => new VideoConversionRequest(entry.Source, entry.FileName,
                    entry.RelativePath, outputDir, outputStems[index], new VideoConversionProgress(progress =>
                    {
                        if (CanPublishProgress(actionTask) && Volatile.Read(ref completedIndex) < index)
                        {
                            scope.Report((index + progress) / items.Length);
                        }
                        dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () =>
                        {
                            if (Volatile.Read(ref completedIndex) < index)
                            {
                                entry.ConvertProgress = progress * 100;
                            }
                        }));
                    }))),
                starting: (index, _) => dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () =>
                    items[index].Status = ExtractionStatus.Processing)),
                completed: completed =>
                {
                    Volatile.Write(ref completedIndex, completed.Index);
                    if (CanPublishProgress(actionTask))
                    {
                        scope.Report(completed.Index + 1, items.Length);
                    }
                    dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () =>
                    {
                        items[completed.Index].Status = completed.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                    }));
                });
            if (_disposed || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatusResource("Status.VideoConversionCanceled"));
            }
            else
            {
                // Conversion retains its captured input independently of later browsing cancellation.
                var execution = jobs.RunAsync(request, inputOwner: sourceLease, cancellationToken: CancellationToken.None);
                sourceLease = null; // Successful admission transfers this exact lease to Shared.
                // A row/setup notification may have replaced the displayed source before Shared admission.
                // Retain processing while revoking the newly admitted local display for that old source.
                if (!CanPresent(actionTask))
                {
                    try
                    {
                        jobs.ClearPresentation();
                    }
                    catch (Exception error)
                    {
                        // Admission already transferred the lease; observe the result even if native clearing fails.
                        failures.Add(error);
                    }
                    try
                    {
                        // Clearing an obsolete source display must not strand its independently leased job.
                        ApplyTerminal(actionTask, () => cancelButton.Visibility = Visibility.Visible);
                    }
                    catch (Exception error)
                    {
                        failures.Add(error);
                    }
                }
                var displayed = await execution;
                result = displayed.Operation;
                if (result.FailedInputOwner is { } failedOwner)
                {
                    _failedInputOwners.Add(failedOwner);
                }
                displayed.ThrowIfUnreportedFailure();
                if (result.Outcome == OperationJobOutcome.Canceled || _cancellationRequested)
                {
                    ApplyTerminal(actionTask, () => status.SetStatusResource("Status.VideoConversionCanceled"));
                }
                else
                {
                    ApplyTerminal(actionTask, () =>
                    {
                        ApplyPresentation(actionTask, () => conversionProgress.Maximum = 100);
                        ApplyPresentation(actionTask, () => conversionProgress.Value = 100);
                        status.SetStatusResource("Status.VideoConversionCompleted",
                            result.Results.Count(static item => item.Result.Success), items.Length,
                            stopwatch.Elapsed.TotalSeconds);
                    });
                }
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        finally
        {
            try
            {
                // Replay Shared accounting, including normal returns before cancellation skipped the observer.
                ApplyTerminal(actionTask, () =>
                {
                    foreach (var entry in items)
                    {
                        entry.Status = ExtractionStatus.Pending;
                    }
                    if (result is not null)
                    {
                        foreach (var completed in result.Results)
                        {
                            items[completed.Index].Status = completed.Result.Success
                                ? ExtractionStatus.Done : ExtractionStatus.Error;
                        }
                    }
                    // Shared collapses terminal progress; this workflow keeps its final batch position visible.
                    ApplyPresentation(actionTask, () => conversionProgress.Visibility = Visibility.Visible);
                    ApplyPresentation(actionTask, () => cancelButton.Visibility = Visibility.Collapsed);
                    ApplyPresentation(actionTask, () => convertButton.Visibility = Visibility.Visible);
                });
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            if (sourceLease is not null)
            {
                try
                {
                    await sourceLease.DisposeAsync();
                }
                catch (Exception error)
                {
                    _failedInputOwners.Add(sourceLease);
                    failures.Add(error);
                }
            }
        }
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Video conversion and cleanup failed.", failures);
        }
    }

    /// <summary>Rejects worker and queued progress after cancellation, retirement or replacement of the caller action.</summary>
    /// <param name="actionTask">The exact action that owns the progress callback.</param>
    /// <returns>Whether the active processing job may still publish progress.</returns>
    private bool CanPublishProgress(Task actionTask) => !Volatile.Read(ref _disposed)
        && !Volatile.Read(ref _cancellationRequested) && !actionTask.IsCompleted
        && ReferenceEquals(Volatile.Read(ref _actionTask), actionTask) && _jobs?.IsRunning == true;

    /// <summary>Revalidates queued native row updates on the owning UI context.</summary>
    /// <param name="actionTask">The action that queued the update.</param>
    /// <param name="mutation">The original progress or status update.</param>
    private void ApplyProgress(Task actionTask, Action mutation)
    {
        if (CanPublishProgress(actionTask))
        {
            mutation();
        }
    }

    /// <summary>Reconciles the captured action even after user cancellation, while rejecting disposed presentation.</summary>
    /// <param name="actionTask">The exact complete caller action.</param>
    /// <param name="mutation">The existing final row or control update.</param>
    private void ApplyTerminal(Task actionTask, Action mutation)
    {
        if (!_disposed && ReferenceEquals(_actionTask, actionTask))
        {
            mutation();
        }
    }

    /// <summary>Checks the separate local-display admission without revoking an independently retained job.</summary>
    /// <param name="actionTask">The action whose source was displayed when conversion was accepted.</param>
    /// <returns>Whether this action may still touch inline progress and controls.</returns>
    private bool CanPresent(Task actionTask) => !_disposed && ReferenceEquals(_presentedAction, actionTask);

    /// <summary>Rejects custom local terminal presentation after source replacement without discarding original results.</summary>
    /// <param name="actionTask">The original display admission.</param>
    /// <param name="mutation">The workflow-specific progress or control update.</param>
    private void ApplyPresentation(Task actionTask, Action mutation)
    {
        if (CanPresent(actionTask))
        {
            mutation();
        }
    }

}
