using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Operations;

namespace NeversoftMultitool;

/// <summary>Owns the video pane's shared batch job, source lease and guarded native progress publication.</summary>
/// <remarks>Entry points run on the pane's UI thread. Archive entries must belong to the retained Explore source.</remarks>
internal sealed class VideoConverterTabConversionController : IDisposable, IAsyncDisposable
{
    private ExportJobPresenter<VideoConverterTabConversionInput, SfdConvertResult>? _jobs;
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No video conversion action owns input retirement.",
        "The video conversion action has already drained.",
        "Video conversion input preparation failed.",
        "Video conversion and cleanup failed.",
        "Video conversion cleanup reporting failed.",
        "Video conversion input retirement failed again.",
        "Video conversion retirement failed.");
    private readonly RetainedWorkflowOperation _workflow;
    // The Shared owner's exact task remains the existing status and native presentation identity.
    private Task _actionTask = Task.CompletedTask;
    private Task? _latestStatusAction;
    private Task? _presentedAction;
    private ScopedWindowWorkflowServices? _latestActionStatus;
    private Task? _disposal;
    private bool _presenterDrainObserved;
    private bool _disposed;
    private bool _cancellationRequested;

    /// <summary>Retains existing independent job cancellation while Shared owns action and source retirement.</summary>
    internal VideoConverterTabConversionController()
    {
        _workflow = RetainedWorkflowOperation.CreateBatchProjected(VideoConversionOperation.GetRetirement, static () => { },
            static error => ExceptionDispatchInfo.Capture(error).Throw(), CancelCurrent, Messages);
    }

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

    /// <summary>Publishes shared composite retirement before presenter or source callbacks can reenter shutdown.</summary>
    /// <returns>The same facade task during an attempt; a failed attempt can retry unfinished Shared input cleanup.</returns>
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

    /// <summary>Joins existing presenter retirement with Shared action ownership without replaying old presenter failures.</summary>
    /// <param name="completion">The facade marker published before cancellation can reenter this controller.</param>
    /// <returns>Completion after both independent owners settle and the original failures reach the facade.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        var retirement = _workflow.DisposeAsync().AsTask();
        List<Exception> failures = [];
        if (!_presenterDrainObserved)
        {
            try
            {
                if (_jobs is not null)
                {
                    await _jobs.DisposeAsync();
                }
            }
            catch (Exception error) { failures.Add(error); }
            finally
            {
                // Presenter failures arrive only after its actual processing and callbacks have drained.
                _presenterDrainObserved = true;
            }
        }
        try { await retirement; }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Video conversion retirement failed.", failures));
        }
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
        _jobs ??= new ExportJobPresenter<VideoConverterTabConversionInput, SfdConvertResult>(
            new VideoConverterTabConversionOperation(), conversion.Progress, conversion.Status, cancelButton,
            presentation.Status.Localization, static result => result.Success);
        Task? actionTask = null;
        ScopedWindowWorkflowServices? actionStatus = null;
        return _workflow.RunTrackedAsync(() => MediaInputLease.Own(snapshot?.AcquireLease()),
            () => RunAsync(actionTask!, items, outputDir, (presentation.Dispatcher, actionStatus!),
                convertButton, cancelButton, conversion, snapshot, _workflow.CaptureInputFailure()), task =>
            {
                actionTask = task;
                _actionTask = task;
                _latestStatusAction = task;
                _presentedAction = task;
                actionStatus = presentation.Status.WithStatusAuthority(
                    () => !_disposed && ReferenceEquals(_latestStatusAction, task), CancellationToken.None);
                _latestActionStatus = actionStatus;
                _cancellationRequested = false;
            });
    }

    /// <summary>Requests cancellation and keeps the conversion controls busy until the worker has actually stopped.</summary>
    /// <returns>Completion of the current job's cancellation and cleanup.</returns>
    public Task CancelAsync() => _workflow.CancelAndDrainAsync();

    /// <summary>Requests the existing presenter cancellation without releasing inputs used by its worker.</summary>
    private void CancelCurrent()
    {
        _cancellationRequested = true;
        _jobs?.Cancel();
    }

    /// <summary>Runs shared execution with immutable plans, inline observations and one independently retained source lease.</summary>
    /// <param name="actionTask">The complete caller continuation published before row notifications can reenter.</param>
    /// <param name="items">The accepted checked rows in stable source order.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="presentation">The original native dispatcher and status authority retained through terminal publication.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversion">The retained native batch progress and live-localized inline status controls.</param>
    /// <param name="snapshot">The captured source identity used to validate archived occurrences; its token is not linked.</param>
    /// <param name="captureInputFailure">The action-local Shared receiver for original marked errors before normalization.</param>
    /// <returns>Completion after the worker and native terminal reconciliation; Shared then retires its retained source.</returns>
    private async Task RunAsync(Task actionTask, SfdFileEntry[] items, string outputDir,
        (DispatcherQueue Dispatcher, ScopedWindowWorkflowServices Status) presentation,
        Button convertButton, Button cancelButton,
        (ProgressBar Progress, TextBlock Status) conversion, BrowserSnapshot? snapshot,
        Action<Exception> captureInputFailure)
    {
        var dispatcher = presentation.Dispatcher;
        var status = presentation.Status;
        var jobs = _jobs ?? throw new InvalidOperationException("Video export presentation has not been admitted.");
        var conversionProgress = conversion.Progress;
        var completedIndex = -1;
        OperationJobResult<VideoConverterTabConversionInput, SfdConvertResult>? result = null;
        List<Exception> failures = [];
        try
        {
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
            var request = new SequentialOperationRequest<VideoConverterTabConversionInput, SfdConvertResult>(
                items.Select((entry, index) => new VideoConverterTabConversionInput(
                    new VideoConversionRequest(entry.Source, entry.FileName,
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
                    })), captureInputFailure)),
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
                        items[completed.Index].Status = GetResultStatus(completed.Result, _cancellationRequested);
                    }));
                });
            if (_disposed || _cancellationRequested)
            {
                ApplyTerminal(actionTask, () => status.SetStatusResource("Status.VideoConversionCanceled"));
            }
            else
            {
                // The retained workflow owns the source through this complete action, independently of browsing.
                var execution = jobs.RunAsync(request, cancellationToken: CancellationToken.None);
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
                        // Shared already owns processing; observe it even when native clearing fails.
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
            captureInputFailure(error);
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
                            items[completed.Index].Status = GetResultStatus(completed.Result,
                                result.CancellationRequested || _cancellationRequested);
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

    /// <summary>Leaves a clean canceled conversion retryable without hiding successful outputs or real failures.</summary>
    /// <param name="result">The converter's unchanged normal return, including its existing cancellation marker.</param>
    /// <param name="cancellationRequested">Whether this batch actually observed cancellation.</param>
    /// <returns>The neutral pending state only for confirmed cancellation; otherwise the original success or error state.</returns>
    private static ExtractionStatus GetResultStatus(SfdConvertResult result, bool cancellationRequested)
    {
        if (result.Success)
        {
            return ExtractionStatus.Done;
        }
        return cancellationRequested && string.Equals(result.ErrorMessage, "Cancelled", StringComparison.Ordinal)
            ? ExtractionStatus.Pending : ExtractionStatus.Error;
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
